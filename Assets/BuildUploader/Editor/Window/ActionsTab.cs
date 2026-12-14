using UnityEngine.UIElements;

namespace BuildUploader
{
    /// <summary>
    /// The batch-wide build actions: methods called before and after the batch and around every build in it.
    /// Each profile also has its own, on the Build tab.
    /// </summary>
    internal sealed class ActionsTab : BuildForSteamTab
    {
        public ActionsTab(BuildForSteamContext context) : base(context)
        {
        }

        public override string Title => "Actions";

        public override string Badge
        {
            get
            {
                int count = Config.BeforeBatch.Count + Config.BeforeEachBuild.Count + Config.AfterEachBuild.Count + Config.AfterBatch.Count;
                return count > 0 ? count.ToString() : null;
            }
        }

        public override void Build(VisualElement page)
        {
            Serialized.Update();
            page.Add(WindowStyle.Callout(Tone.Info, "Run your own code around a build",
                "Drop a C# script to call one of its public static methods, or an asset (a ScriptableObject, a prefab or a component on it) to call one of its public methods, then pick the method and fill in its parameters.",
                "A parameter of type BuildActionContext is filled in for you: the row, its folder, the version, and Unity's BuildReport after a build. A method that returns false, or throws, stops the batch.",
                "Order: Before batch → for each profile: Before each build → the profile's own → build → the profile's own → After each build → After batch."));

            page.Add(Columns(out VisualElement left, out VisualElement right));
            left.Add(ListCard(nameof(SteamBuildConfig.BeforeBatch), "Before batch",
                "Once, before anything in the project is changed.", BuildActionStage.BeforeBatch));
            left.Add(ListCard(nameof(SteamBuildConfig.BeforeEachBuild), "Before each build",
                "Once the row's overrides and Build Profile are in place, before scripts compile for it.", BuildActionStage.BeforeBuild));
            right.Add(ListCard(nameof(SteamBuildConfig.AfterEachBuild), "After each build",
                "Once a build succeeded and its folder is complete (manifest, steam_appid.txt, copied files).", BuildActionStage.AfterBuild));
            right.Add(ListCard(nameof(SteamBuildConfig.AfterBatch), "After batch",
                "Once at the end, succeeded or not, after the project is put back. Cannot stop anything.", BuildActionStage.AfterBatch));
        }

        private VisualElement ListCard(string property, string listTitle, string help, BuildActionStage stage)
        {
            VisualElement card = WindowStyle.Card();
            card.Add(new BuildActionList(Serialized, property, listTitle, help, () => Context.SampleContext(stage), Context.Report, Context.RequestRebuild));
            return card;
        }
    }
}
