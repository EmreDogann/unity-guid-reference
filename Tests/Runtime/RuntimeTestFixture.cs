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
    ///     Base class for PlayMode tests. After each test it unloads every scene the test loaded or created, and
    ///     destroys every object it made or handed to <see cref="Track" />.
    /// </summary>
    public abstract class RuntimeTestFixture
    {
        private readonly List<Object> _created = new List<Object>();
        private readonly List<Scene> _scenes = new List<Scene>();

        /// <summary>The copy of the runtime test scene that the last <see cref="LoadTestScene" /> loaded.</summary>
        protected Scene TestScene { get; private set; }

        [UnityTearDown]
        public IEnumerator TearDownScenes()
        {
            // Destroyed first, so the scenes unloading after them also clear the lookup of objects that outlived theirs.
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

        /// <summary>Loads another copy of the runtime test scene, additively.</summary>
        protected IEnumerator LoadTestScene()
        {
            yield return SceneManager.LoadSceneAsync(RuntimeTestData.SceneName, LoadSceneMode.Additive);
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

        /// <summary>
        ///     A runtime scene whose registry lists each of <paramref name="guids" /> for a new object. Returns the objects.
        /// </summary>
        protected GameObject[] AddRegistryScene(string name, params GUID[] guids)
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

        /// <summary>Destroys <paramref name="obj" /> after the test, such as a scene object moved to DontDestroyOnLoad.</summary>
        protected void Track(Object obj)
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
