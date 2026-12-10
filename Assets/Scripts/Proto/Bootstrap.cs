using System;
using System.IO;
using System.Threading.Tasks;
using MmdRuntime;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Proto
{
    /// <summary>
    /// P0 の立ち上げ：シーンが空でも、Play するだけで
    /// 1.5 m 角の平面・モデル（実寸）・近接見下ろしカメラ・キー移動が揃う。
    /// </summary>
    public static class Bootstrap
    {
        public const string ModelAssetPath = "Assets/Models/nui01.glb";

        /// <summary>平面 1.5 m 角（Unity の Plane は 10 m 角）。</summary>
        public static readonly Vector3 GroundScale = new Vector3(0.15f, 1f, 0.15f);

        /// <summary>モデルからのカメラ位置オフセット（近接・やや見下ろし）。</summary>
        public static readonly Vector3 CameraOffset = new Vector3(0f, 0.4f, -0.5f);

        /// <summary>注視点の高さ（モデル約 13 cm の中ほど）。</summary>
        public const float LookHeight = 0.07f;

        /// <summary>リポジトリ直下 = プロジェクトルートの絶対パス。</summary>
        public static string ProjectRoot => Path.GetFullPath(Path.Combine(Application.dataPath, ".."));

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
        static void OnBeforeSceneLoad()
        {
            // 最初のシーンのオブジェクト（既存の Main Camera など）が揃ってから構築する。
            SceneManager.sceneLoaded -= OnFirstSceneLoaded;
            SceneManager.sceneLoaded += OnFirstSceneLoaded;
        }

        static async void OnFirstSceneLoaded(Scene scene, LoadSceneMode mode)
        {
            SceneManager.sceneLoaded -= OnFirstSceneLoaded;
            try
            {
                await SetupAsync();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
            }
        }

        /// <summary>
        /// 平面 → モデル → カメラ → WalkController の順で構築し、モデルのルートを返す。
        /// </summary>
        /// <param name="uninterrupted">エディットモードから呼ぶときは true（<see cref="ModelLoader"/> 参照）。</param>
        public static async Task<GameObject> SetupAsync(bool uninterrupted = false)
        {
            CreateGround();
            EnsureLight();

            var loader = new ModelLoader(uninterrupted);
            var modelPath = Path.Combine(ProjectRoot, ModelAssetPath);
            var model = await loader.LoadAsync(modelPath);
            model.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            model.transform.localScale = Vector3.one; // 実寸のまま。拡大禁止

            // 付与ボーン（P2）と足 IK（P3）：静止姿勢のうちに登録し、WalkController より先に付ける
            var grantsPath = Path.ChangeExtension(modelPath, ".grants.json");
            var ikPath = Path.ChangeExtension(modelPath, ".ik.json");
            if (File.Exists(grantsPath))
            {
                IkTable ik = null;
                if (File.Exists(ikPath))
                    ik = GrantBone.LoadIkTable(ikPath);
                else
                    Debug.LogWarning($"[Bootstrap] IK table not found: {ikPath}");
                model.AddComponent<GrantBone>().Initialize(GrantBone.LoadTable(grantsPath), ik);
            }
            else
            {
                Debug.LogWarning($"[Bootstrap] grant table not found: {grantsPath}");
            }

            var cam = EnsureMainCamera();
            var follow = cam.GetComponent<FollowCamera>();
            if (follow == null) follow = cam.gameObject.AddComponent<FollowCamera>();
            follow.Configure(model.transform, CameraOffset, LookHeight);
            follow.Snap();

            // エディットモードでは AddComponent で Awake が呼ばれないので、静止姿勢の記録を明示的に行う
            model.AddComponent<WalkController>().Initialize();
            return model;
        }

        static GameObject CreateGround()
        {
            var ground = GameObject.CreatePrimitive(PrimitiveType.Plane);
            ground.name = "Ground";
            ground.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            ground.transform.localScale = GroundScale;
            return ground;
        }

        static void EnsureLight()
        {
            foreach (var l in UnityEngine.Object.FindObjectsByType<Light>(FindObjectsSortMode.None))
            {
                if (l.type == LightType.Directional) return;
            }

            var go = new GameObject("Directional Light");
            var light = go.AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            go.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
        }

        static Camera EnsureMainCamera()
        {
            var cam = Camera.main;
            if (cam == null)
            {
                var go = new GameObject("Main Camera") { tag = "MainCamera" };
                cam = go.AddComponent<Camera>();
            }
            cam.nearClipPlane = 0.01f;
            cam.farClipPlane = 50f;
            return cam;
        }
    }
}
