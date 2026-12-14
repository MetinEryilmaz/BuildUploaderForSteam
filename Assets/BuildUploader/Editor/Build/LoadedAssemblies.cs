using System.Collections.Generic;
using System.Reflection;

namespace BuildUploader
{
    /// <summary>
    /// The assemblies loaded in the editor. Unity 6.6 and newer have a public API for this, which skips
    /// assemblies Unity has unloaded, and warn about the app domain's list; older versions ask the app domain.
    /// </summary>
    internal static class LoadedAssemblies
    {
        public static IEnumerable<Assembly> All()
        {
#if UNITY_6000_6_OR_NEWER
            return UnityEngine.Assemblies.CurrentAssemblies.GetLoadedAssemblies();
#else
            return System.AppDomain.CurrentDomain.GetAssemblies();
#endif
        }
    }
}
