using System;
using System.IO;
using System.Text;
using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>The line a reference stores, and finding it in a file.</summary>
    public class CachedTargetTests : GuidTestFixture
    {
        private const string Guid = "a0000000000000000000000000000001";
        private const string SceneGuid = "b0000000000000000000000000000002";
        private const string Line = "guidref/" + Guid + "/" + SceneGuid + "/12345678901234567890/UnityEngine.BoxCollider/";
        private const string EntryLine = "guidref/entry/" + Guid + "/UnityEngine.BoxCollider/";

        private readonly string _file = Path.Combine("Temp", "CachedTargetTests.bin");

        [TearDown]
        public void DeleteFile()
        {
            File.Delete(_file);
        }

        private FileGuids Read(string content, int bufferSize = GuidFileReader.BufferSize)
        {
            File.WriteAllText(_file, content);
            return GuidFileReader.Read(_file, bufferSize);
        }

        [Test]
        public void Line_KeepsEveryField()
        {
            Assert.IsTrue(CachedTarget.TryParse(Line, out CachedTarget target));

            Assert.AreEqual(Guid, target.Guid.ToString());
            Assert.AreEqual(SceneGuid, target.Scene.ToString());
            Assert.AreEqual(12345678901234567890UL, target.FileId);
            Assert.AreEqual(Hash128.Compute("UnityEngine.BoxCollider"), target.Type);
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("guidref/")]
        [TestCase("guidref/" + Guid)]
        [TestCase("guidref/" + Guid + "/" + SceneGuid + "/123/UnityEngine.BoxCollider", Description = "No end")]
        [TestCase("guidref/" + Guid + "/" + SceneGuid + "/123//", Description = "No type")]
        [TestCase("guidref/" + Guid + "/" + SceneGuid + "/12x/UnityEngine.BoxCollider/")]
        [TestCase("guidref/" + Guid + "/b000/123/UnityEngine.BoxCollider/")]
        [TestCase("guidref/z0000000000000000000000000000001/" + SceneGuid + "/123/UnityEngine.BoxCollider/")]
        [TestCase("x" + Line)]
        [TestCase(EntryLine, Description = "An entry isn't a reference")]
        public void OtherText_IsNotATarget(string text)
        {
            Assert.IsFalse(CachedTarget.TryParse(text, out _));
        }

        [Test]
        public void Describe_GivesTheTargetsSceneFileIdAndType()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            var collider = go.AddComponent<BoxCollider>();
            var holder = go.AddComponent<GuidReferenceHolder>();
            GUID guid = Parse(Guid);

            foreach (Object obj in new Object[] { go, collider, holder })
            {
                Assert.IsTrue(CachedTarget.TryParse(CachedTarget.Describe(guid, obj), out CachedTarget target), obj.GetType().Name);
                Assert.AreEqual(guid, target.Guid);
                Assert.AreEqual(AssetDatabase.GUIDFromAssetPath(scene.path), target.Scene);
                Assert.AreEqual(GuidUtility.ComputeHash(obj, 0), GuidHash.Compute(target.Scene, target.FileId, 0));
            }

            Assert.AreEqual(CachedTarget.Describe(guid, go), CachedTarget.Describe(guid, go.transform), "A Transform stands for its GameObject.");
            Assert.IsEmpty(CachedTarget.Describe(guid, CreatePrefabAsset(new GameObject("Prefab"), "Prefab")));
        }

        /// <summary>A script's asset GUID survives a class rename.</summary>
        [Test]
        public void TypeId_IsTheScriptOfAMonoBehaviour_AndTheNameOfABuiltInType()
        {
            GameObject go = CreateGameObject(CreateScene());
            var holder = go.AddComponent<GuidReferenceHolder>();
            string script = AssetDatabase.GetAssetPath(MonoScript.FromMonoBehaviour(holder));

            Assert.AreEqual(AssetDatabase.AssetPathToGUID(script), CachedTarget.GetTypeId(holder));
            Assert.AreEqual("UnityEngine.BoxCollider", CachedTarget.GetTypeId(go.AddComponent<BoxCollider>()));
            Assert.AreEqual("UnityEngine.GameObject", CachedTarget.GetTypeId(go));
        }

        [Test]
        public void Reader_FindsLinesBetweenOtherText_EachOnce()
        {
            string other = Line.Replace("/12345678901234567890/", "/7/");
            FileGuids file = Read($"guidref/ guidref/guidref/{Line}\n  value: {other}\n{Line}{EntryLine}guidref/entry/{SceneGuid}/x/ guidref/{Guid}");

            CachedTarget.TryParse(Line, out CachedTarget first);
            CachedTarget.TryParse(other, out CachedTarget second);
            CollectionAssert.AreEqual(new[] { first, second }, file.References);
            CollectionAssert.AreEqual(new[] { Parse(Guid), Parse(SceneGuid) }, file.Registered);
        }

        /// <summary>A line can start in one piece and end in the next.</summary>
        [Test]
        public void Reader_FindsALine_WhereverThePiecesMeet()
        {
            const int size = 2 * GuidFileReader.MaxLineLength;
            for (int before = 0; before < 2 * size; before += 7)
            {
                FileGuids file = Read(new string('g', before) + Line + EntryLine + new string('.', size), size);
                Assert.AreEqual(1, file.References.Length, $"{before} bytes before the line");
                Assert.AreEqual(1, file.Registered.Length, $"{before} bytes before the line");
            }

            Assert.IsTrue(Read("").IsEmpty);
        }

        /// <summary>Projects that don't force text have binary scenes.</summary>
        [Test]
        public void Reader_FindsTheSameInABinaryFile([Values] bool text)
        {
            Scene scene = CreateScene();
            GameObject target = CreateGameObject(scene, "Target");
            var holder = CreateGameObject(scene, "Holder").AddComponent<GuidReferenceHolder>();
            holder.array = new[] { new GuidReference(), new GuidReference() };
            GUID guid = Assign(holder, "gameObjectRef", target);
            Assign(holder, "array.Array.data[1]", target);

            InternalEditorUtility.SaveToSerializedFileAndForget(EditorUtility.CollectDeepHierarchy(scene.GetRootGameObjects()), _file, text);
            Assert.AreEqual(text, File.ReadAllText(_file, Encoding.ASCII).StartsWith("%YAML", StringComparison.Ordinal));

            FileGuids file = GuidFileReader.Read(_file);
            CachedTarget.TryParse(CachedTarget.Describe(guid, target), out CachedTarget expected);
            CollectionAssert.AreEqual(new[] { expected }, file.References);
            CollectionAssert.AreEqual(new[] { expected.Guid }, file.Registered);
        }
    }
}
