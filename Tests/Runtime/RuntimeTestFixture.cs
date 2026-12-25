using System.Collections;
using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace EmreeDev.UnityGuidReference.Tests
{
    /// <summary>
    ///     This is the base class for Play Mode tests. After each test, it unloads the scenes that the test loaded, and
    ///     destroys the objects that it created or passed to <see cref="DestroyAfterTest" />.
    /// </summary>
    public abstract class RuntimeTestFixture
    {
        private readonly List<Object> _created = new List<Object>();
        private readonly List<Scene> _scenes = new List<Scene>();

        /// <summary>Gets the scene that was last loaded with <see cref="LoadTestScene" />.</summary>
        protected Scene TestScene { get; private set; }

        [UnityTearDown]
        public IEnumerator TearDownScenes()
        {
            // The objects are destroyed first, because the lookup only removes the GUIDs of destroyed objects when a
            // scene unloads.
            foreach (Object created in _created)
            {
                if (created)
                {
                    Object.Destroy(created);
                }
            }

            _created.Clear();
            yield return null;
            for (int i = _scenes.Count - 1; i >= 0; i--)
            {
                if (_scenes[i].isLoaded)
                {
                    yield return SceneManager.UnloadSceneAsync(_scenes[i]);
                }
            }

            _scenes.Clear();
        }

        /// <summary>Loads a test scene additively, even if a copy of it is already loaded.</summary>
        protected IEnumerator LoadTestScene(string name = RuntimeTestData.SceneName)
        {
            yield return SceneManager.LoadSceneAsync(name, LoadSceneMode.Additive);
            TestScene = SceneManager.GetSceneAt(SceneManager.sceneCount - 1);
            _scenes.Add(TestScene);
        }

        protected Scene CreateRuntimeScene(string name)
        {
            Scene scene = SceneManager.CreateScene(name);
            _scenes.Add(scene);
            return scene;
        }

        protected GameObject CreateRuntimeObject(string name)
        {
            var go = new GameObject(name);
            _created.Add(go);
            return go;
        }

        /// <summary>Creates a scene at runtime with a new object for each GUID, and returns the objects.</summary>
        protected GameObject[] CreateSceneWithRegistry(string name, params GUID[] guids)
        {
            Scene scene = CreateRuntimeScene(name);
            GameObject root = CreateRuntimeObject(GuidRegistry.ObjectName);
            SceneManager.MoveGameObjectToScene(root, scene);
            root.SetActive(false);
            var registry = root.AddComponent<GuidRegistry>();
            var targets = new GameObject[guids.Length];
            for (int i = 0; i < guids.Length; i++)
            {
                targets[i] = CreateRuntimeObject($"{name}Target{i}");
                SceneManager.MoveGameObjectToScene(targets[i], scene);
                registry.entries.Add(new GuidRegistry.Entry { guid = guids[i].ToString(), target = targets[i] });
            }

            root.SetActive(true);
            return targets;
        }

        /// <summary>
        ///     Destroys the object after the test. This is needed for objects that are no longer in a test scene, for
        ///     example in DontDestroyOnLoad.
        /// </summary>
        protected void DestroyAfterTest(Object obj)
        {
            _created.Add(obj);
        }

        internal static GuidRegistry FindRegistry(Scene scene)
        {
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                if (root.TryGetComponent(out GuidRegistry registry))
                {
                    return registry;
                }
            }

            return null;
        }

        protected static GameObject FindRoot(Scene scene, string name)
        {
            GameObject go = scene.GetRootGameObjects().FirstOrDefault(root => root.name == name);
            Assert.IsNotNull(go, $"{scene.name} has no root object {name}.");
            return go;
        }
    }
}
