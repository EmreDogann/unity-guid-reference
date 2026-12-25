using EmreeDev.UnityGuidReference.Editor;
using NUnit.Framework;
using UnityEngine;

namespace EmreeDev.UnityGuidReference.Tests
{
    public class GuidHashTests
    {
        // The expected values were computed independently of the code that is tested here.
        [TestCase("0123456789abcdef0123456789abcdef", 1UL, 0U, "f3e47b835c8b2bf8d169d4c452553f47")]
        [TestCase("fedcba9876543210fedcba9876543210", 0x7fffffffffffffffUL, 0U, "afe70f60118645907eae9f0d9907bb82")]
        [TestCase("0123456789abcdef0123456789abcdef", 1234567890123UL, 1U, "eb91262c2d07f370a3ecc55524562770")]
        public void Hash_MatchesGoldenValues(string sceneGuid, ulong fileId, uint salt, string expected)
        {
            Assert.IsTrue(GUID.TryParse(sceneGuid, out GUID scene));

            Assert.AreEqual(expected, GuidHash.ComputeGuid(scene, fileId, salt).ToString());
        }

        [TestCase(5UL, 0UL, 5UL)]
        [TestCase(0x8000000000000005UL, 0UL, 5UL)]
        [TestCase(0x0f0fUL, 0x00ffUL, 0x0ff0UL)]
        [TestCase(0xffffffffffffffffUL, 0x8000000000000000UL, 0x7fffffffffffffffUL)]
        public void Hash_NormalizeFileId(ulong targetObjectId, ulong targetPrefabId, ulong expected)
        {
            Assert.AreEqual(expected, GuidHash.NormalizeFileId(targetObjectId, targetPrefabId));
        }
    }
}
