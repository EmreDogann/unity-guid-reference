using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Builds a Windows 64-bit player of the runtime test scene.
    /// </summary>
    [Explicit]
    [Category("PlayerBuild")]
    public class PlayerBuildTests
    {
        private const string BuildFolder = "Temp/GuidRegistryPlayerBuild";

        [TearDown]
        public void TearDown()
        {
            RuntimeTestScenes.Delete();
            if (Directory.Exists(BuildFolder))
            {
                Directory.Delete(BuildFolder, true);
            }
        }

        [Test]
        [Timeout(1800000)]
        public void PlayerBuild_LeavesEditorOnlyEntryFieldsOut()
        {
            RuntimeTestScenes.Create();

            BuildReport report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = new[] { RuntimeTestData.ScenePath },
                locationPathName = $"{BuildFolder}/Player.exe",
                target = BuildTarget.StandaloneWindows64,
                targetGroup = BuildTargetGroup.Standalone,
                options = BuildOptions.DetailedBuildReport
            });

            string[] problems = report.steps.SelectMany(step => step.messages)
                .Where(m => m.type != LogType.Log)
                .Select(m => $"{m.type}: {m.content}")
                .ToArray();
            Assert.AreEqual(BuildResult.Succeeded, report.summary.result, string.Join("\n", problems));

            // An Editor-only field that reached the build would show up as a layout mismatch.
            string[] layoutProblems = problems
                .Where(p => p.IndexOf("serializ", System.StringComparison.OrdinalIgnoreCase) >= 0 ||
                            p.IndexOf("layout", System.StringComparison.OrdinalIgnoreCase) >= 0)
                .ToArray();
            CollectionAssert.IsEmpty(layoutProblems);

            // The hint prefab is referenced only by the Editor-only rebind hint.
            string[] packedPaths = report.packedAssets.SelectMany(p => p.contents)
                .Select(c => c.sourceAssetPath)
                .Distinct()
                .ToArray();
            // Control: an asset referenced by an ordinary field is listed, so the list can show the hint prefab.
            CollectionAssert.Contains(packedPaths, RuntimeTestData.ControlMaterialPath);
            CollectionAssert.DoesNotContain(packedPaths, RuntimeTestData.HintPrefabPath);
        }
    }
}
