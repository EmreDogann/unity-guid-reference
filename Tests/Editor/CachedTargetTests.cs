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
    /// <summary>Tests the line that a reference stores about its target, and how it is found in files.</summary>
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

        private FileGuids WriteAndReadGuids(string content, int bufferSize = GuidFileReader.BufferSize)
        {
            File.WriteAllText(_file, content);
            return GuidFileReader.ReadGuids(_file, bufferSize);
        }

        [Test]
        public void Line_KeepsEveryField()
        {
            Assert.IsTrue(CachedTarget.TryParseReferenceLine(Line, out CachedTarget target));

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
            Assert.IsFalse(CachedTarget.TryParseReferenceLine(text, out _));
        }

        [Test]
        public void ReferenceLine_HoldsTheTargetsSceneFileIdAndType()
        {
            Scene scene = CreateScene();
            GameObject go = CreateGameObject(scene);
            var collider = go.AddComponent<BoxCollider>();
            var holder = go.AddComponent<GuidReferenceHolder>();
            GUID guid = ParseGuid(Guid);

            foreach (Object obj in new Object[] { go, collider, holder })
            {
                Assert.IsTrue(CachedTarget.TryParseReferenceLine(CachedTarget.FormatReferenceLine(guid, obj), out CachedTarget target), obj.GetType().Name);
                Assert.AreEqual(guid, target.Guid);
                Assert.AreEqual(AssetDatabase.GUIDFromAssetPath(scene.path), target.Scene);
                Assert.AreEqual(GuidUtility.ComputeDeterministicGuid(obj, 0), GuidHash.ComputeGuid(target.Scene, target.FileId, 0));
            }

            Assert.AreEqual(CachedTarget.FormatReferenceLine(guid, go), CachedTarget.FormatReferenceLine(guid, go.transform), "A Transform stands for its GameObject.");
            Assert.IsEmpty(CachedTarget.FormatReferenceLine(guid, CreatePrefabAsset(new GameObject("Prefab"), "Prefab")));
        }

        /// <summary>
        ///     The type ID of a script is its asset GUID, because that stays the same when the class is renamed.
        /// </summary>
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
            FileGuids file = WriteAndReadGuids($"guidref/ guidref/guidref/{Line}\n  value: {other}\n{Line}{EntryLine}guidref/entry/{SceneGuid}/x/ guidref/{Guid}");

            CachedTarget.TryParseReferenceLine(Line, out CachedTarget first);
            CachedTarget.TryParseReferenceLine(other, out CachedTarget second);
            CollectionAssert.AreEqual(new[] { first, second }, file.References);
            CollectionAssert.AreEqual(new[] { ParseGuid(Guid), ParseGuid(SceneGuid) }, file.Registered);
        }

        /// <summary>Files are read in pieces, so a line can start in one piece and end in the next.</summary>
        [Test]
        public void Reader_FindsALine_WhereverThePiecesMeet()
        {
            const int size = 2 * GuidFileReader.MaxLineLength;
            for (int before = 0; before < 2 * size; before += 7)
            {
                FileGuids file = WriteAndReadGuids(new string('g', before) + Line + EntryLine + new string('.', size), size);
                Assert.AreEqual(1, file.References.Length, $"{before} bytes before the line");
                Assert.AreEqual(1, file.Registered.Length, $"{before} bytes before the line");
            }

            Assert.IsTrue(WriteAndReadGuids("").IsEmpty);
        }

        /// <summary>Scenes are saved as binary files in projects that don't force text.</summary>
        [Test]
        public void Reader_FindsTheSameInABinaryFile([Values] bool text)
        {
            Scene scene = CreateScene();
            GameObject target = CreateGameObject(scene, "Target");
            var holder = CreateGameObject(scene, "Holder").AddComponent<GuidReferenceHolder>();
            holder.array = new[] { new GuidReference(), new GuidReference() };
            GUID guid = AssignReference(holder, "gameObjectRef", target);
            AssignReference(holder, "array.Array.data[1]", target);

            InternalEditorUtility.SaveToSerializedFileAndForget(EditorUtility.CollectDeepHierarchy(scene.GetRootGameObjects()), _file, text);
            Assert.AreEqual(text, File.ReadAllText(_file, Encoding.ASCII).StartsWith("%YAML", StringComparison.Ordinal));

            FileGuids file = GuidFileReader.ReadGuids(_file);
            CachedTarget.TryParseReferenceLine(CachedTarget.FormatReferenceLine(guid, target), out CachedTarget expected);
            CollectionAssert.AreEqual(new[] { expected }, file.References);
            CollectionAssert.AreEqual(new[] { expected.Guid }, file.Registered);
        }
    }
}
