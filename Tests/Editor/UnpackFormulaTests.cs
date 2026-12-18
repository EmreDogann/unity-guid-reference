using System.Collections.Generic;
using System.Linq;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     Unity doesn't document the fileID an unpacked object gets. GUIDs rely on it being
    ///     <c>(a ^ p) &amp; 0x7fffffffffffffff</c>, so every object must keep its normalised fileID through an unpack,
    ///     in memory and after save and reload.
    /// </summary>
    public class UnpackFormulaTests : GuidTestFixture
    {
        public enum PrefabKind
        {
            Plain,
            Nested,
            Variant,
            VariantOfVariant,
            DeepNested,
            VariantOfNested
        }

        [Test]
        public void Unpack_KeepsNormalizedFileIds(
            [Values] PrefabKind kind,
            [Values(PrefabUnpackMode.OutermostRoot, PrefabUnpackMode.Completely)] PrefabUnpackMode mode)
        {
            Scene scene = CreateScene();
            GameObject asset = CreatePrefabs(scene)[kind];
            GameObject instance = InstantiatePrefab(asset, scene);
            instance.name = "Instance";
            Dictionary<string, ulong> before = GetNormalizedIds(instance);

            Unpack(instance, mode);
            CollectionAssert.AreEquivalent(before, GetNormalizedIds(instance), "In memory after unpack");

            scene = SaveAndReopen(scene);
            GameObject reopened = FindRoot(scene, "Instance");
            CollectionAssert.AreEquivalent(before, GetNormalizedIds(reopened), "After save and reload");
        }

        /// <summary>Unpacks one level at a time, outermost first, until no prefab instance is left.</summary>
        [Test]
        public void Unpack_OneLevelAtATime_KeepsNormalizedFileIds([Values] PrefabKind kind)
        {
            Scene scene = CreateScene();
            GameObject instance = InstantiatePrefab(CreatePrefabs(scene)[kind], scene);
            instance.name = "Instance";
            Dictionary<string, ulong> before = GetNormalizedIds(instance);

            for (int level = 0; level < 10; level++)
            {
                GameObject next = instance.GetComponentsInChildren<Transform>(true)
                    .Select(t => t.gameObject)
                    .FirstOrDefault(PrefabUtility.IsOutermostPrefabInstanceRoot);
                if (!next)
                {
                    break;
                }

                Unpack(next, PrefabUnpackMode.OutermostRoot);
                CollectionAssert.AreEquivalent(before, GetNormalizedIds(instance), $"After unpacking level {level}");
            }

            Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(instance), "Some prefab instance is left.");
            scene = SaveAndReopen(scene);
            CollectionAssert.AreEquivalent(before, GetNormalizedIds(FindRoot(scene, "Instance")), "After save and reload");
        }

        /// <summary>
        ///     Overrides on the instance: an added GameObject, an added component on a nested object, and a removed
        ///     component.
        /// </summary>
        [Test]
        public void Unpack_WithInstanceOverrides_KeepsNormalizedFileIds(
            [Values(PrefabKind.Nested, PrefabKind.VariantOfVariant)] PrefabKind kind,
            [Values(PrefabUnpackMode.OutermostRoot, PrefabUnpackMode.Completely)] PrefabUnpackMode mode)
        {
            Scene scene = CreateScene();
            GameObject instance = InstantiatePrefab(CreatePrefabs(scene)[kind], scene);
            instance.name = "Instance";
            BoxCollider removed = instance.GetComponentInChildren<BoxCollider>(true);
            Transform nested = removed.transform;
            Object.DestroyImmediate(removed);
            nested.gameObject.AddComponent<CapsuleCollider>();
            new GameObject("AddedOnInstance").transform.SetParent(nested);
            Assert.IsTrue(PrefabUtility.HasPrefabInstanceAnyOverrides(instance, false));
            scene = SaveAndReopen(scene);
            instance = FindRoot(scene, "Instance");
            Dictionary<string, ulong> before = GetNormalizedIds(instance);

            Unpack(instance, mode);
            CollectionAssert.AreEquivalent(before, GetNormalizedIds(instance), "In memory after unpack");

            scene = SaveAndReopen(scene);
            CollectionAssert.AreEquivalent(before, GetNormalizedIds(FindRoot(scene, "Instance")), "After save and reload");
        }

        private static Dictionary<PrefabKind, GameObject> CreatePrefabs(Scene scene)
        {
            var plainRoot = new GameObject("Plain");
            var child = new GameObject("Child");
            child.transform.SetParent(plainRoot.transform);
            child.AddComponent<BoxCollider>();
            GameObject plain = CreatePrefabAsset(plainRoot, "Plain");

            var nestedRoot = new GameObject("Nested");
            new GameObject("Own").transform.SetParent(nestedRoot.transform);
            ((GameObject)PrefabUtility.InstantiatePrefab(plain, scene)).transform.SetParent(nestedRoot.transform);
            GameObject nested = CreatePrefabAsset(nestedRoot, "Nested");

            // Saving an instance root as a new prefab makes a variant. This one also adds a nested prefab.
            var variantRoot = (GameObject)PrefabUtility.InstantiatePrefab(plain, scene);
            variantRoot.AddComponent<SphereCollider>();
            ((GameObject)PrefabUtility.InstantiatePrefab(nested, scene)).transform.SetParent(variantRoot.transform);
            GameObject variant = CreatePrefabAsset(variantRoot, "Variant");

            var variantOfVariantRoot = (GameObject)PrefabUtility.InstantiatePrefab(variant, scene);
            new GameObject("Added").transform.SetParent(variantOfVariantRoot.transform);
            GameObject variantOfVariant = CreatePrefabAsset(variantOfVariantRoot, "VariantOfVariant");
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(variantOfVariant));

            // Three levels: DeepNested holds Nested, which holds Plain.
            var deepRoot = new GameObject("DeepNested");
            ((GameObject)PrefabUtility.InstantiatePrefab(nested, scene)).transform.SetParent(deepRoot.transform);
            new GameObject("DeepOwn").AddComponent<CapsuleCollider>().transform.SetParent(deepRoot.transform);
            GameObject deepNested = CreatePrefabAsset(deepRoot, "DeepNested");

            // A variant whose base holds a nested prefab, overriding something inside the nested one.
            var variantOfNestedRoot = (GameObject)PrefabUtility.InstantiatePrefab(deepNested, scene);
            variantOfNestedRoot.GetComponentInChildren<BoxCollider>().gameObject.AddComponent<SphereCollider>();
            GameObject variantOfNested = CreatePrefabAsset(variantOfNestedRoot, "VariantOfNested");
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(variantOfNested));

            return new Dictionary<PrefabKind, GameObject>
            {
                { PrefabKind.DeepNested, deepNested },
                { PrefabKind.VariantOfNested, variantOfNested },
                { PrefabKind.Plain, plain },
                { PrefabKind.Nested, nested },
                { PrefabKind.Variant, variant },
                { PrefabKind.VariantOfVariant, variantOfVariant }
            };
        }

        /// <summary>Every GameObject and component below the root, keyed by sibling-index path and component index.</summary>
        private static Dictionary<string, ulong> GetNormalizedIds(GameObject root)
        {
            var ids = new Dictionary<string, ulong>();
            foreach (Transform transform in root.GetComponentsInChildren<Transform>(true))
            {
                string path = GetPath(transform, root.transform);
                ids.Add(path, GetNormalizedId(transform.gameObject));

                Component[] components = transform.GetComponents<Component>();
                for (int i = 0; i < components.Length; i++)
                {
                    ids.Add($"{path}:{components[i].GetType().Name}#{i}", GetNormalizedId(components[i]));
                }
            }

            return ids;
        }

        private static ulong GetNormalizedId(Object obj)
        {
            GlobalObjectId id = GlobalObjectId.GetGlobalObjectIdSlow(obj);
            Assert.AreNotEqual(0UL, id.targetObjectId, $"{obj} has no identity.");
            return GuidHash.NormalizeFileId(id);
        }

        private static string GetPath(Transform transform, Transform root)
        {
            string path = string.Empty;
            for (Transform t = transform; t != root; t = t.parent)
            {
                path = $"/{t.GetSiblingIndex()}{path}";
            }

            return path;
        }
    }
}
