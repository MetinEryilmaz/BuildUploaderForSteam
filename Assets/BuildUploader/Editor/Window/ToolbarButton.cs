#if UNITY_6000_3_OR_NEWER
using UnityEditor.Toolbars;

namespace BuildUploader
{
    /// <summary>
    /// A button for Unity's main toolbar that opens the window. Unity 6.3 is the first version with a public
    /// toolbar API; on older versions the window opens from Tools > Build Uploader for Steam only.
    /// Unity adds new toolbar elements hidden: right-click the toolbar to show it, and Unity keeps that choice.
    /// </summary>
    internal static class ToolbarButton
    {
        private const string ElementPath = "Build Uploader for Steam";

        [MainToolbarElement(ElementPath, defaultDockPosition = MainToolbarDockPosition.Right)]
        public static MainToolbarElement Create() =>
            new MainToolbarButton(new MainToolbarContent(Icons.Small, Api.ProductName + ": build your game and upload it to Steam"), BuildForSteamWindow.Open);
    }
}
#endif
