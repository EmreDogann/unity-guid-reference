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
    ///     Unity doesn't document which fileID an object gets when its prefab instance is unpacked, but the GUIDs rely
    ///     on it being <c>(a ^ p) &amp; 0x7fffffffffffffff</c>. These tests check that the normalised fileID stays the
    ///     same after an unpack, both in memory and after saving and reopening the scene.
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

        public enum UnpackPlan
        {
            Completely,
            OneLevelAtATime
        }

        /// <summary>
        ///     The instance is unpacked until no prefab instance is left, starting with the outermost one. The scene is
        ///     saved and reopened after each step.
        /// </summary>
        [Test]
        public void Unpack_KeepsNormalizedFileIds([Values] PrefabKind kind, [Values] UnpackPlan plan)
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

                UnpackInstance(next, plan == UnpackPlan.Completely ? PrefabUnpackMode.Completely : PrefabUnpackMode.OutermostRoot);
                CollectionAssert.AreEquivalent(before, GetNormalizedIds(instance), $"In memory after unpack {level}");

                scene = SaveAndReopen(scene);
                instance = FindRoot(scene, "Instance");
                CollectionAssert.AreEquivalent(before, GetNormalizedIds(instance), $"After unpack {level}, saved and reloaded");
            }

            Assert.IsFalse(PrefabUtility.IsPartOfPrefabInstance(instance), "Some prefab instance is left.");
        }

        /// <summary>
        ///     The instance has an added GameObject, an added component on a nested object and a removed component.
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

            UnpackInstance(instance, mode);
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

            // Saving the root of an instance as a new prefab creates a variant. This variant also contains a nested
            // prefab.
            var variantRoot = (GameObject)PrefabUtility.InstantiatePrefab(plain, scene);
            variantRoot.AddComponent<SphereCollider>();
            ((GameObject)PrefabUtility.InstantiatePrefab(nested, scene)).transform.SetParent(variantRoot.transform);
            GameObject variant = CreatePrefabAsset(variantRoot, "Variant");

            var variantOfVariantRoot = (GameObject)PrefabUtility.InstantiatePrefab(variant, scene);
            new GameObject("Added").transform.SetParent(variantOfVariantRoot.transform);
            GameObject variantOfVariant = CreatePrefabAsset(variantOfVariantRoot, "VariantOfVariant");
            Assert.AreEqual(PrefabAssetType.Variant, PrefabUtility.GetPrefabAssetType(variantOfVariant));

            // This prefab has three levels, because DeepNested contains Nested, which contains Plain.
            var deepRoot = new GameObject("DeepNested");
            ((GameObject)PrefabUtility.InstantiatePrefab(nested, scene)).transform.SetParent(deepRoot.transform);
            new GameObject("DeepOwn").AddComponent<CapsuleCollider>().transform.SetParent(deepRoot.transform);
            GameObject deepNested = CreatePrefabAsset(deepRoot, "DeepNested");

            // The base of this variant contains a nested prefab, and the variant overrides an object inside of it.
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

        /// <summary>
        ///     Returns the normalised fileIDs of all GameObjects and components below the root. The keys are made from
        ///     sibling and component indexes, because names don't have to be unique.
        /// </summary>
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
