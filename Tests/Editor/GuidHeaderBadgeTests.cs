using System.Collections;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using UnityEngine.UIElements;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>The header badge caches each component's state; every change that matters must show at once.</summary>
    public class GuidHeaderBadgeTests : GuidTestFixture
    {
        private static bool HasGuid(Object target, out string refusal)
        {
            Assert.IsTrue(GuidHeaderBadge.TryGetState(new[] { target }, out bool hasGuid, out refusal),
                $"{target} gets no badge.");
            return hasGuid;
        }

        [Test]
        public void Badge_FollowsCreateRemoveAndUndo()
        {
            Scene scene = CreateScene();
            BoxCollider collider = CreateGameObject(scene).AddComponent<BoxCollider>();
            Assert.IsFalse(HasGuid(collider, out string refusal));
            Assert.IsNull(refusal);

            GUID guid = CreateGuid(collider);
            Assert.IsTrue(HasGuid(collider, out _));

            Undo.IncrementCurrentGroup();
            GuidUtility.RemoveGuid(collider, guid);
            Assert.IsFalse(HasGuid(collider, out _));

            Undo.PerformUndo();
            Assert.IsTrue(HasGuid(collider, out _));
        }

        /// <summary>The popup rebuilds on the next update, after the test runner's own, so each step waits two frames.</summary>
        [UnityTest]
        public IEnumerator Popup_FollowsCreateRemoveAndUndo()
        {
            Scene scene = CreateScene();
            BoxCollider collider = CreateGameObject(scene).AddComponent<BoxCollider>();
            var popup = new GuidBadgePopup(new Object[] { collider });
            VisualElement root = popup.CreateGUI();
            string Shown() => root.Q<Label>(className: "guid-popup__guid")?.text;
            popup.OnOpen();
            try
            {
                Assert.IsNull(Shown());

                GUID guid = CreateGuid(collider);
                yield return null;
                yield return null;
                Assert.AreEqual(guid.ToString(), Shown());

                Undo.IncrementCurrentGroup();
                GuidUtility.RemoveGuid(collider, guid);
                yield return null;
                yield return null;
                Assert.IsNull(Shown(), "The popup still lists the removed GUID.");

                Undo.PerformUndo();
                yield return null;
                yield return null;
                Assert.AreEqual(guid.ToString(), Shown(), "The popup didn't follow the undo.");
            }
            finally
            {
                popup.OnClose();
            }
        }

        [Test]
        public void Badge_InAnUntitledScene_IsRefused_UntilTheSceneIsSaved()
        {
            Scene scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            BoxCollider collider = CreateGameObject(scene).AddComponent<BoxCollider>();
            Assert.IsFalse(HasGuid(collider, out string refusal));
            Assert.AreEqual(GuidUtility.UntitledSceneMessage, refusal);

            Assert.IsTrue(EditorSceneManager.SaveScene(scene, ScenePath("Saved")));

            Assert.IsFalse(HasGuid(collider, out refusal));
            Assert.IsNull(refusal);
        }

        [Test]
        public void Badge_IsHidden_ForTheRegistryAndForAssets()
        {
            Scene scene = CreateScene();
            CreateGuid(CreateGameObject(scene));
            GuidRegistry registry = GuidRegistryUtility.TryGetRegistry(scene);
            var root = new GameObject("Prefab");
            root.AddComponent<BoxCollider>();
            GameObject asset = CreatePrefabAsset(root, "Prefab");

            Assert.IsFalse(GuidHeaderBadge.TryGetState(new Object[] { registry }, out _, out _));
            Assert.IsFalse(GuidHeaderBadge.TryGetState(new Object[] { asset.GetComponent<BoxCollider>() }, out _, out _));
        }

        [Test]
        public void Badge_SeveralTargets_IsLinkedOnlyWhenAllHaveAGuid()
        {
            Scene scene = CreateScene();
            BoxCollider first = CreateGameObject(scene, "First").AddComponent<BoxCollider>();
            BoxCollider second = CreateGameObject(scene, "Second").AddComponent<BoxCollider>();
            CreateGuid(first);

            Assert.IsTrue(GuidHeaderBadge.TryGetState(new Object[] { first, second }, out bool allHaveGuid, out _));
            Assert.IsFalse(allHaveGuid);

            CreateGuid(second);
            Assert.IsTrue(GuidHeaderBadge.TryGetState(new Object[] { first, second }, out allHaveGuid, out _));
            Assert.IsTrue(allHaveGuid);
        }
    }
}
