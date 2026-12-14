using System;
using System.Collections.Generic;
using System.Reflection;
using UnityEditor;
using UnityEditor.UIElements;
using UnityEngine;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace BuildUploader
{
    /// <summary>
    /// Edits a list of <see cref="BuildAction"/>s the way the Inspector edits a UnityEvent: drop a C# script
    /// or an asset, pick one of its methods, fill in its parameters. Bound to the config through serialized
    /// properties, so every edit has undo.
    /// </summary>
    internal sealed class BuildActionList : VisualElement
    {
        private readonly SerializedObject serialized;
        private readonly string path;
        private readonly Func<BuildActionContext> sampleContext;
        private readonly Action<string, Tone> report;
        private readonly Action changed;
        private readonly VisualElement rows;
        private readonly Label count;

        /// <param name="sampleContext">The context a Run click passes, standing in for the real one.</param>
        /// <param name="changed">Called when an action is added, removed, moved or repointed, not on every keystroke.</param>
        public BuildActionList(SerializedObject serialized, string path, string title, string help,
            Func<BuildActionContext> sampleContext, Action<string, Tone> report, Action changed)
        {
            this.serialized = serialized;
            this.path = path;
            this.sampleContext = sampleContext;
            this.report = report;
            this.changed = changed;
            AddToClassList("sbu-actions");

            VisualElement head = WindowStyle.WithClass(new VisualElement(), "sbu-actions__head");
            head.Add(WindowStyle.WithClass(new Label(title), "sbu-actions__title"));
            count = WindowStyle.Badge(string.Empty, Tone.Muted);
            head.Add(count);
            Button add = WindowStyle.Button("Add", Add);
            add.AddToClassList("sbu-button--small");
            add.tooltip = "Add an action: a script's static method, or a method of an asset.";
            head.Add(add);
            Add(head);
            if (!string.IsNullOrEmpty(help))
            {
                Add(WindowStyle.CardMeta(help));
            }

            rows = new VisualElement();
            Add(rows);
            Fill();
        }

        private SerializedProperty List
        {
            get
            {
                serialized.Update();
                return serialized.FindProperty(path);
            }
        }

        private void Fill()
        {
            rows.Clear();
            SerializedProperty list = List;
            if (list == null)
            {
                return;
            }

            count.text = list.arraySize.ToString();
            count.style.display = list.arraySize > 0 ? DisplayStyle.Flex : DisplayStyle.None;
            for (int i = 0; i < list.arraySize; i++)
            {
                rows.Add(Row(list.GetArrayElementAtIndex(i), i, list.arraySize));
            }
        }

        private VisualElement Row(SerializedProperty element, int index, int size)
        {
            string elementPath = element.propertyPath;
            BuildAction action = Read(element);
            bool resolved = BuildActions.TryResolve(action, out MethodInfo method, out string error);

            VisualElement row = WindowStyle.WithClass(new VisualElement(), "sbu-action");
            row.EnableInClassList("sbu-action--off", !action.Enabled);
            VisualElement main = WindowStyle.WithClass(new VisualElement(), "sbu-action__main");
            row.Add(main);

            var enabled = new Toggle { value = action.Enabled, tooltip = "Run this action. Off keeps it without running it." };
            enabled.RegisterValueChangedCallback(change =>
            {
                Edit(elementPath, property => property.FindPropertyRelative(nameof(BuildAction.Enabled)).boolValue = change.newValue);
                row.EnableInClassList("sbu-action--off", !change.newValue);
            });
            main.Add(enabled);

            var target = WindowStyle.WithClass(new ObjectField { objectType = typeof(Object), allowSceneObjects = false, value = action.Target }, "sbu-action__target");
            target.tooltip = "A C# script, for its public static methods, or an asset (ScriptableObject, prefab, component on a prefab), for its public methods.";
            target.RegisterValueChangedCallback(change => Repoint(elementPath, change.newValue, null));
            main.Add(target);

            Button pick = WindowStyle.WithClass(WindowStyle.Button(MethodLabel(action, resolved), null), "sbu-action__method");
            pick.SetEnabled(action.Target != null);
            pick.tooltip = action.Target == null ? "Drop a script or an asset first." : "Pick the method to call.";
            pick.clicked += () => ShowMethods(elementPath, action, pick);
            main.Add(pick);

            Button run = Small("Run", () => Run(elementPath), "Call it now, with a stand-in context, to try it.");
            run.SetEnabled(resolved);
            main.Add(run);
            Button up = Small("↑", () => Move(index, index - 1), "Run earlier");
            up.SetEnabled(index > 0);
            main.Add(up);
            Button down = Small("↓", () => Move(index, index + 1), "Run later");
            down.SetEnabled(index < size - 1);
            main.Add(down);
            main.Add(Small("×", () => Remove(index), "Remove this action"));

            if (resolved)
            {
                AddArguments(row, elementPath, method);
            }
            else if (action.Target != null && !string.IsNullOrWhiteSpace(action.Method))
            {
                row.Add(WindowStyle.WithClass(new Label(error), "sbu-action__hint"));
            }

            return row;
        }

        private void AddArguments(VisualElement row, string elementPath, MethodInfo method)
        {
            ParameterInfo[] parameters = method.GetParameters();
            if (parameters.Length == 0)
            {
                return;
            }

            VisualElement args = WindowStyle.WithClass(new VisualElement(), "sbu-action__args");
            SerializedProperty arguments = serialized.FindProperty(elementPath).FindPropertyRelative(nameof(BuildAction.Arguments));
            for (int i = 0; i < parameters.Length; i++)
            {
                ParameterInfo parameter = parameters[i];
                SerializedProperty argument = i < arguments.arraySize ? arguments.GetArrayElementAtIndex(i) : null;
                var stored = new BuildActionArgument
                {
                    Value = argument?.FindPropertyRelative(nameof(BuildActionArgument.Value)).stringValue ?? string.Empty,
                    Object = argument?.FindPropertyRelative(nameof(BuildActionArgument.Object)).objectReferenceValue
                };
                args.Add(ArgumentField(elementPath, i, parameter, stored));
            }

            row.Add(args);
        }

        private VisualElement ArgumentField(string elementPath, int index, ParameterInfo parameter, BuildActionArgument stored)
        {
            Type type = parameter.ParameterType;
            string label = $"{parameter.Name} ({BuildActions.TypeName(type)})";
            object value = BuildActions.Parse(parameter, stored);

            if (type == typeof(BuildActionContext))
            {
                return WindowStyle.WithClass(new Label($"{parameter.Name}: filled in by the tool with this batch, row and build."), "sbu-action__hint");
            }

            if (typeof(Object).IsAssignableFrom(type))
            {
                var field = new ObjectField(label) { objectType = type, allowSceneObjects = false, value = value as Object };
                field.RegisterValueChangedCallback(change => SetArgument(elementPath, index, null, change.newValue, true));
                return field;
            }

            if (type == typeof(string))
            {
                return Bind(new TextField(label) { value = (string)value }, elementPath, index);
            }

            if (type == typeof(bool))
            {
                return Bind(new Toggle(label) { value = (bool)value }, elementPath, index);
            }

            if (type == typeof(int))
            {
                return Bind(new IntegerField(label) { value = (int)value }, elementPath, index);
            }

            if (type == typeof(long))
            {
                return Bind(new LongField(label) { value = (long)value }, elementPath, index);
            }

            if (type == typeof(float))
            {
                return Bind(new FloatField(label) { value = (float)value }, elementPath, index);
            }

            if (type == typeof(double))
            {
                return Bind(new DoubleField(label) { value = (double)value }, elementPath, index);
            }

            if (type == typeof(Vector2))
            {
                return Bind(new Vector2Field(label) { value = (Vector2)value }, elementPath, index);
            }

            if (type == typeof(Vector3))
            {
                return Bind(new Vector3Field(label) { value = (Vector3)value }, elementPath, index);
            }

            if (type == typeof(Color))
            {
                return Bind(new ColorField(label) { value = (Color)value }, elementPath, index);
            }

            if (type.IsEnum)
            {
                var current = (Enum)value;
                if (type.IsDefined(typeof(FlagsAttribute), false))
                {
                    var flags = new EnumFlagsField(label, current);
                    flags.RegisterValueChangedCallback(change => SetArgument(elementPath, index, change.newValue.ToString(), null, false));
                    return flags;
                }

                var field = new EnumField(label, current);
                field.RegisterValueChangedCallback(change => SetArgument(elementPath, index, change.newValue.ToString(), null, false));
                return field;
            }

            return WindowStyle.WithClass(new Label($"{label}: not supported"), "sbu-action__hint");
        }

        private VisualElement Bind<T>(BaseField<T> field, string elementPath, int index)
        {
            field.RegisterValueChangedCallback(change => SetArgument(elementPath, index, BuildActions.Format(change.newValue), null, false));
            return field;
        }

        private void ShowMethods(string elementPath, BuildAction action, VisualElement anchor)
        {
            var menu = new GenericMenu();
            menu.AddItem(new GUIContent("No method"), string.IsNullOrEmpty(action.Method), () => Repoint(elementPath, action.Target, null));
            menu.AddSeparator(string.Empty);
            List<BuildActions.Choice> choices = BuildActions.Choices(action.Target);
            if (choices.Count == 0)
            {
                menu.AddDisabledItem(new GUIContent(action.Target is MonoScript
                    ? "This script has no public static methods"
                    : "No public methods"));
            }

            foreach (BuildActions.Choice choice in choices)
            {
                if (!choice.Supported)
                {
                    menu.AddDisabledItem(new GUIContent($"{choice.MenuPath}  –  can't fill {choice.Unsupported}"));
                    continue;
                }

                bool current = choice.Target == action.Target && choice.Method.Name == action.Method && BuildActions.SameSignature(choice.Method, action.Parameters);
                menu.AddItem(new GUIContent(choice.MenuPath), current, () => Repoint(elementPath, choice.Target, choice.Method));
            }

            menu.DropDown(anchor.worldBound);
        }

        /// <summary>Points an action at a target and method, resetting its arguments to the method's defaults.</summary>
        private void Repoint(string elementPath, Object target, MethodInfo method)
        {
            Edit(elementPath, property =>
            {
                property.FindPropertyRelative(nameof(BuildAction.Target)).objectReferenceValue = target;
                property.FindPropertyRelative(nameof(BuildAction.Method)).stringValue = method != null ? method.Name : string.Empty;
                property.FindPropertyRelative(nameof(BuildAction.Parameters)).stringValue = method != null ? BuildActions.Signature(method) : string.Empty;
                SerializedProperty arguments = property.FindPropertyRelative(nameof(BuildAction.Arguments));
                ParameterInfo[] parameters = method != null ? method.GetParameters() : Array.Empty<ParameterInfo>();
                arguments.arraySize = parameters.Length;
                for (int i = 0; i < parameters.Length; i++)
                {
                    BuildActionArgument initial = BuildActions.DefaultArgument(parameters[i]);
                    SerializedProperty argument = arguments.GetArrayElementAtIndex(i);
                    argument.FindPropertyRelative(nameof(BuildActionArgument.Value)).stringValue = initial.Value;
                    argument.FindPropertyRelative(nameof(BuildActionArgument.Object)).objectReferenceValue = null;
                }
            });
            Structure();
        }

        private void SetArgument(string elementPath, int index, string value, Object reference, bool isObject)
        {
            Edit(elementPath, property =>
            {
                SerializedProperty arguments = property.FindPropertyRelative(nameof(BuildAction.Arguments));
                if (arguments.arraySize <= index)
                {
                    arguments.arraySize = index + 1;
                }

                SerializedProperty argument = arguments.GetArrayElementAtIndex(index);
                if (isObject)
                {
                    argument.FindPropertyRelative(nameof(BuildActionArgument.Object)).objectReferenceValue = reference;
                }
                else
                {
                    argument.FindPropertyRelative(nameof(BuildActionArgument.Value)).stringValue = value ?? string.Empty;
                }
            });
        }

        private void Add()
        {
            SerializedProperty list = List;
            int index = list.arraySize;
            list.arraySize++;
            SerializedProperty added = list.GetArrayElementAtIndex(index);
            added.FindPropertyRelative(nameof(BuildAction.Enabled)).boolValue = true;
            added.FindPropertyRelative(nameof(BuildAction.Target)).objectReferenceValue = null;
            added.FindPropertyRelative(nameof(BuildAction.Method)).stringValue = string.Empty;
            added.FindPropertyRelative(nameof(BuildAction.Parameters)).stringValue = string.Empty;
            added.FindPropertyRelative(nameof(BuildAction.Arguments)).arraySize = 0;
            serialized.ApplyModifiedProperties();
            Structure();
        }

        private void Remove(int index)
        {
            SerializedProperty list = List;
            if (index < list.arraySize)
            {
                list.DeleteArrayElementAtIndex(index);
                serialized.ApplyModifiedProperties();
            }

            Structure();
        }

        private void Move(int from, int to)
        {
            SerializedProperty list = List;
            if (to >= 0 && to < list.arraySize)
            {
                list.MoveArrayElement(from, to);
                serialized.ApplyModifiedProperties();
            }

            Structure();
        }

        private void Run(string elementPath)
        {
            serialized.Update();
            SerializedProperty element = serialized.FindProperty(elementPath);
            if (element == null)
            {
                return;
            }

            BuildAction action = Read(element);
            bool ok = BuildActions.Invoke(action, sampleContext?.Invoke(), out string error);
            report?.Invoke(ok ? $"Ran {BuildActions.Describe(action)}" : error, ok ? Tone.Success : Tone.Error);
        }

        private void Edit(string elementPath, Action<SerializedProperty> edit)
        {
            serialized.Update();
            SerializedProperty element = serialized.FindProperty(elementPath);
            if (element == null)
            {
                return;
            }

            edit(element);
            serialized.ApplyModifiedProperties();
        }

        private void Structure()
        {
            Fill();
            changed?.Invoke();
        }

        private static BuildAction Read(SerializedProperty element)
        {
            var action = new BuildAction
            {
                Enabled = element.FindPropertyRelative(nameof(BuildAction.Enabled)).boolValue,
                Target = element.FindPropertyRelative(nameof(BuildAction.Target)).objectReferenceValue,
                Method = element.FindPropertyRelative(nameof(BuildAction.Method)).stringValue,
                Parameters = element.FindPropertyRelative(nameof(BuildAction.Parameters)).stringValue
            };
            SerializedProperty arguments = element.FindPropertyRelative(nameof(BuildAction.Arguments));
            for (int i = 0; i < arguments.arraySize; i++)
            {
                SerializedProperty argument = arguments.GetArrayElementAtIndex(i);
                action.Arguments.Add(new BuildActionArgument
                {
                    Value = argument.FindPropertyRelative(nameof(BuildActionArgument.Value)).stringValue,
                    Object = argument.FindPropertyRelative(nameof(BuildActionArgument.Object)).objectReferenceValue
                });
            }

            return action;
        }

        private static string MethodLabel(BuildAction action, bool resolved)
        {
            if (action.Target == null)
            {
                return "No target";
            }

            if (string.IsNullOrWhiteSpace(action.Method))
            {
                return "Pick a method…";
            }

            return (resolved ? string.Empty : "⚠ ") + BuildActions.Describe(action);
        }

        private static Button Small(string text, Action onClick, string tooltip)
        {
            Button button = WindowStyle.Button(text, onClick);
            button.AddToClassList("sbu-button--small");
            button.tooltip = tooltip;
            return button;
        }
    }
}
