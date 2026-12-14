using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;
using Debug = UnityEngine.Debug;
using Object = UnityEngine.Object;

namespace BuildUploader
{
    /// <summary>
    /// Finds the methods a <see cref="BuildAction"/> can call, turns its stored arguments into values and calls
    /// it. Supported parameters: string, bool, int, long, float, double, any enum, Vector2, Vector3, Color, any
    /// UnityEngine.Object type, and <see cref="BuildActionContext"/>, which the tool fills in.
    /// </summary>
    public static class BuildActions
    {
        /// <summary>A method that can be picked for a target, and the object it runs on.</summary>
        public sealed class Choice
        {
            public Object Target;
            public MethodInfo Method;
            public string MenuPath = string.Empty;
            public bool Supported;
            public string Unsupported = string.Empty;
        }

        private static readonly HashSet<Type> BaseTypes = new()
        {
            typeof(object), typeof(Object), typeof(Component), typeof(Behaviour), typeof(MonoBehaviour), typeof(ScriptableObject)
        };

        private static readonly Dictionary<string, Type> ScriptTypes = new();

        public static bool IsSupportedParameter(Type type)
        {
            if (type.IsByRef || type.IsPointer || type.IsGenericType)
            {
                return false;
            }

            return type == typeof(string) || type == typeof(bool) || type == typeof(int) || type == typeof(long) || type == typeof(float) ||
                   type == typeof(double) || type.IsEnum || type == typeof(Vector2) || type == typeof(Vector3) || type == typeof(Color) ||
                   typeof(Object).IsAssignableFrom(type) || type == typeof(BuildActionContext);
        }

        /// <summary>The class a script declares: the one Unity knows for it, or else the type named like the file.</summary>
        public static Type ScriptClass(MonoScript script)
        {
            if (script == null)
            {
                return null;
            }

            Type known = script.GetClass();
            if (known != null)
            {
                return known;
            }

            string path = AssetDatabase.GetAssetPath(script);
            if (ScriptTypes.TryGetValue(path, out Type cached))
            {
                return cached;
            }

            Match match = Regex.Match(script.text ?? string.Empty, @"^\s*namespace\s+([\w.]+)", RegexOptions.Multiline);
            string ns = match.Success ? match.Groups[1].Value : null;
            Type found = null;
            foreach (Assembly assembly in LoadedAssemblies.All())
            {
                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException exception)
                {
                    types = exception.Types.Where(type => type != null).ToArray();
                }

                foreach (Type type in types)
                {
                    if (type.Name == script.name && !type.IsNested && (found == null || type.Namespace == ns))
                    {
                        found = type;
                    }
                }
            }

            ScriptTypes[path] = found;
            return found;
        }

        /// <summary>Every public method that can be picked for a target; a prefab's components are offered too, like a UnityEvent does.</summary>
        public static List<Choice> Choices(Object target)
        {
            var choices = new List<Choice>();
            if (target == null)
            {
                return choices;
            }

            if (target is MonoScript script)
            {
                Type type = ScriptClass(script);
                if (type != null)
                {
                    AddMethods(choices, target, type, BindingFlags.Public | BindingFlags.Static | BindingFlags.DeclaredOnly, type.Name);
                }

                return choices;
            }

            Object owner = target is Component component ? component.gameObject : target;
            if (owner is GameObject gameObject)
            {
                AddMethods(choices, gameObject, typeof(GameObject), BindingFlags.Public | BindingFlags.Instance, nameof(GameObject));
                foreach (Component each in gameObject.GetComponents<Component>())
                {
                    if (each != null)
                    {
                        AddMethods(choices, each, each.GetType(), BindingFlags.Public | BindingFlags.Instance, each.GetType().Name);
                    }
                }

                return choices;
            }

            AddMethods(choices, target, target.GetType(), BindingFlags.Public | BindingFlags.Instance, target.GetType().Name);
            return choices;
        }

        /// <summary>The method an action calls, or why it cannot be called.</summary>
        public static bool TryResolve(BuildAction action, out MethodInfo method, out string error)
        {
            method = null;
            if (action.Target == null)
            {
                error = "An action has no target.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(action.Method))
            {
                error = $"An action on {action.Target.name} has no method picked.";
                return false;
            }

            foreach (Choice choice in Choices(action.Target))
            {
                if (choice.Target == action.Target && choice.Method.Name == action.Method && SameSignature(choice.Method, action.Parameters))
                {
                    if (!choice.Supported)
                    {
                        error = $"{Describe(action)} takes a parameter the window cannot fill: {choice.Unsupported}.";
                        return false;
                    }

                    method = choice.Method;
                    error = string.Empty;
                    return true;
                }
            }

            error = $"{action.Target.name} has no public method {action.Method}({ReadableSignature(action.Parameters)}) any more.";
            return false;
        }

        /// <summary>Runs the enabled actions in order; stops at the first that fails and says why.</summary>
        public static bool RunAll(IList<BuildAction> actions, BuildActionContext context, out string error)
        {
            error = string.Empty;
            if (actions == null)
            {
                return true;
            }

            foreach (BuildAction action in actions)
            {
                if (action == null || !action.Enabled)
                {
                    continue;
                }

                if (!Invoke(action, context, out error))
                {
                    return false;
                }
            }

            return true;
        }

        /// <summary>Calls one action. False when it cannot be called, throws or returns false.</summary>
        public static bool Invoke(BuildAction action, BuildActionContext context, out string error)
        {
            if (!TryResolve(action, out MethodInfo method, out error))
            {
                Debug.LogError("[BuildUploader] " + error);
                return false;
            }

            ParameterInfo[] parameters = method.GetParameters();
            object[] values = new object[parameters.Length];
            for (int i = 0; i < parameters.Length; i++)
            {
                BuildActionArgument argument = action.Arguments != null && i < action.Arguments.Count ? action.Arguments[i] : null;
                values[i] = parameters[i].ParameterType == typeof(BuildActionContext) ? context : Parse(parameters[i], argument);
            }

            string name = Describe(action);
            try
            {
                object result = method.Invoke(method.IsStatic ? null : action.Target, values);
                if (result is bool succeeded && !succeeded)
                {
                    error = $"{name} returned false.";
                    Debug.LogError("[BuildUploader] " + error);
                    return false;
                }

                Debug.Log($"[BuildUploader] Ran {name} ({(context != null ? context.Stage.ToString() : "by hand")}).");
                return true;
            }
            catch (Exception exception)
            {
                Exception cause = exception is TargetInvocationException { InnerException: { } inner } ? inner : exception;
                Debug.LogException(cause);
                error = $"{name} threw {cause.GetType().Name}: {cause.Message}";
                return false;
            }
        }

        /// <summary>The value the window starts a new parameter with: its default when it has one.</summary>
        public static BuildActionArgument DefaultArgument(ParameterInfo parameter)
        {
            var argument = new BuildActionArgument();
            if (parameter.HasDefaultValue && parameter.DefaultValue != null && !typeof(Object).IsAssignableFrom(parameter.ParameterType))
            {
                argument.Value = Format(parameter.DefaultValue);
            }

            return argument;
        }

        public static object Parse(ParameterInfo parameter, BuildActionArgument argument)
        {
            Type type = parameter.ParameterType;
            string text = argument?.Value ?? string.Empty;
            if (typeof(Object).IsAssignableFrom(type))
            {
                return argument != null && argument.Object != null && type.IsInstanceOfType(argument.Object) ? argument.Object : null;
            }

            if (type == typeof(string))
            {
                return text;
            }

            string trimmed = text.Trim();
            if (type == typeof(bool))
            {
                return trimmed == "1" || string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase);
            }

            if (type == typeof(int))
            {
                return int.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out int value) ? value : 0;
            }

            if (type == typeof(long))
            {
                return long.TryParse(trimmed, NumberStyles.Integer, CultureInfo.InvariantCulture, out long value) ? value : 0L;
            }

            if (type == typeof(float))
            {
                return float.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out float value) ? value : 0f;
            }

            if (type == typeof(double))
            {
                return double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out double value) ? value : 0d;
            }

            if (type.IsEnum)
            {
                try
                {
                    return trimmed.Length == 0 ? Activator.CreateInstance(type) : Enum.Parse(type, trimmed, true);
                }
                catch (ArgumentException)
                {
                    return Activator.CreateInstance(type);
                }
            }

            if (type == typeof(Vector2))
            {
                float[] parts = Floats(trimmed, 2);
                return new Vector2(parts[0], parts[1]);
            }

            if (type == typeof(Vector3))
            {
                float[] parts = Floats(trimmed, 3);
                return new Vector3(parts[0], parts[1], parts[2]);
            }

            if (type == typeof(Color))
            {
                return ColorUtility.TryParseHtmlString(trimmed.StartsWith("#", StringComparison.Ordinal) ? trimmed : "#" + trimmed, out Color color) ? color : Color.white;
            }

            return parameter.HasDefaultValue ? parameter.DefaultValue : null;
        }

        /// <summary>A value as the window stores it: invariant numbers, enum names, "x,y,z" vectors, "#RRGGBBAA" colours.</summary>
        public static string Format(object value)
        {
            switch (value)
            {
                case null:
                    return string.Empty;
                case bool flag:
                    return flag ? "true" : "false";
                case float number:
                    return number.ToString("R", CultureInfo.InvariantCulture);
                case double number:
                    return number.ToString("R", CultureInfo.InvariantCulture);
                case IFormattable formattable when !(value is Enum):
                    return formattable.ToString(null, CultureInfo.InvariantCulture);
                case Vector2 vector:
                    return string.Format(CultureInfo.InvariantCulture, "{0},{1}", vector.x, vector.y);
                case Vector3 vector:
                    return string.Format(CultureInfo.InvariantCulture, "{0},{1},{2}", vector.x, vector.y, vector.z);
                case Color color:
                    return "#" + ColorUtility.ToHtmlStringRGBA(color);
                default:
                    return value.ToString();
            }
        }

        /// <summary>Parameter type names, comma-separated, as stored on an action.</summary>
        /// <summary>
        /// Whether a method still has the parameter types an action saved. An action saved before 1.2 names this
        /// tool's types with its old namespace, SteamBuildUploader.
        /// </summary>
        public static bool SameSignature(MethodInfo method, string saved) =>
            Signature(method) == (saved ?? string.Empty).Replace("SteamBuildUploader.", "BuildUploader.");

        public static string Signature(MethodInfo method) => string.Join(",", method.GetParameters().Select(parameter => parameter.ParameterType.FullName));

        /// <summary>The action as code: Type.Method(int, string).</summary>
        public static string Describe(BuildAction action)
        {
            if (action == null || action.Target == null)
            {
                return "No target";
            }

            if (string.IsNullOrWhiteSpace(action.Method))
            {
                return $"{action.Target.name}: no method";
            }

            string owner = action.Target is MonoScript script ? (ScriptClass(script)?.Name ?? script.name) : action.Target.GetType().Name;
            return $"{owner}.{action.Method}({ReadableSignature(action.Parameters)})";
        }

        public static string TypeName(Type type)
        {
            if (type == typeof(string)) return "string";
            if (type == typeof(bool)) return "bool";
            if (type == typeof(int)) return "int";
            if (type == typeof(long)) return "long";
            if (type == typeof(float)) return "float";
            if (type == typeof(double)) return "double";
            return type.Name;
        }

        private static string ReadableSignature(string signature)
        {
            if (string.IsNullOrEmpty(signature))
            {
                return string.Empty;
            }

            return string.Join(", ", signature.Split(',').Select(name =>
            {
                Type type = Type.GetType(name);
                if (type != null)
                {
                    return TypeName(type);
                }

                int dot = name.LastIndexOf('.');
                return dot >= 0 ? name.Substring(dot + 1) : name;
            }));
        }

        private static void AddMethods(List<Choice> choices, Object target, Type type, BindingFlags flags, string menuPrefix)
        {
            foreach (MethodInfo method in type.GetMethods(flags).OrderBy(method => method.Name, StringComparer.Ordinal))
            {
                if (method.IsSpecialName || method.IsGenericMethodDefinition || BaseTypes.Contains(method.DeclaringType) ||
                    method.GetCustomAttributes(typeof(ObsoleteAttribute), true).Length > 0)
                {
                    continue;
                }

                ParameterInfo[] parameters = method.GetParameters();
                ParameterInfo unsupported = parameters.FirstOrDefault(parameter => !IsSupportedParameter(parameter.ParameterType) || parameter.IsOut);
                string readable = string.Join(", ", parameters.Select(parameter => TypeName(parameter.ParameterType)));
                choices.Add(new Choice
                {
                    Target = target,
                    Method = method,
                    MenuPath = $"{menuPrefix}/{method.Name} ({readable})",
                    Supported = unsupported == null,
                    Unsupported = unsupported == null ? string.Empty : $"{TypeName(unsupported.ParameterType)} {unsupported.Name}"
                });
            }
        }

        private static float[] Floats(string text, int count)
        {
            var values = new float[count];
            string[] parts = text.Split(',');
            for (int i = 0; i < count && i < parts.Length; i++)
            {
                float.TryParse(parts[i].Trim(), NumberStyles.Float, CultureInfo.InvariantCulture, out values[i]);
            }

            return values;
        }
    }
}
