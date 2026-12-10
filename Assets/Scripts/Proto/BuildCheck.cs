using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;
using Debug = UnityEngine.Debug;
#if UNITY_EDITOR
using UnityEditor;
using UnityEditor.SceneManagement;
#endif

namespace Proto
{
    /// <summary>
    /// ヘッドレス起動確認。
    /// Unity -batchmode -quit -projectPath . -executeMethod Proto.BuildCheck.Run -logFile -
    ///
    /// -quit 付きの -executeMethod は Run() から戻った時点で終了するため、
    /// 立ち上げ処理（async）は専用の SynchronizationContext で Run() 内で同期的に回し切る。
    /// また ScreenCapture.CaptureScreenshot はエディットモードでは Game ビューが描画されず
    /// ファイルが出力されないため、メインカメラを RenderTexture に描画して PNG を保存する。
    /// </summary>
    public static class BuildCheck
    {
        public const string ScreenshotRelativePath = "docs/proto/p0_boot.png";
        const int ShotWidth = 1280;
        const int ShotHeight = 720;
        static readonly TimeSpan SetupTimeout = TimeSpan.FromSeconds(120);
        static readonly TimeSpan SettleTime = TimeSpan.FromSeconds(3);

        public static void Run()
        {
#if UNITY_EDITOR
            try
            {
                // シーンは空のまま動くことを確認するため、空のシーンから始める（保存はしない）。
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

                var model = RunSync(() => Bootstrap.SetupAsync(uninterrupted: true), SetupTimeout);
                if (model == null)
                    throw new InvalidOperationException("Bootstrap returned no model");

                var renderers = model.GetComponentsInChildren<Renderer>(true).Length;
                var bounds = CalcBounds(model);
                Debug.Log($"[BuildCheck] model='{model.name}' renderers={renderers} " +
                          $"bounds.center={bounds.center:F3} bounds.size={bounds.size:F3}");

                if (Application.isBatchMode)
                {
                    var path = CaptureScreenshot();
                    Debug.Log($"[BuildCheck] screenshot saved: {path}");
                }

                Debug.Log("PROTO_BOOT_OK");
                EditorApplication.Exit(0);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                Debug.LogError("PROTO_BOOT_FAILED");
                EditorApplication.Exit(1);
            }
#else
            Debug.LogError("Proto.BuildCheck.Run is editor-only");
#endif
        }

#if UNITY_EDITOR
        static string CaptureScreenshot()
        {
            var cam = Camera.main;
            if (cam == null)
                throw new InvalidOperationException("Main camera not found");

            var follow = cam.GetComponent<FollowCamera>();
            if (follow != null) follow.Snap();

            var path = Path.Combine(Bootstrap.ProjectRoot, ScreenshotRelativePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);

            // シェーダーの非同期コンパイル中はプレースホルダ描画になるので、同期コンパイルにして数秒描画を回す。
            var prevAsync = EditorSettings.asyncShaderCompilation;
            EditorSettings.asyncShaderCompilation = false;

            var rt = new RenderTexture(ShotWidth, ShotHeight, 24, RenderTextureFormat.ARGB32);
            var tex = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            var prevTarget = cam.targetTexture;
            var prevActive = RenderTexture.active;
            try
            {
                cam.targetTexture = rt;
                var sw = Stopwatch.StartNew();
                while (sw.Elapsed < SettleTime)
                {
                    cam.Render();
                    Thread.Sleep(100);
                }
                cam.Render();

                RenderTexture.active = rt;
                tex.ReadPixels(new Rect(0, 0, ShotWidth, ShotHeight), 0, 0);
                tex.Apply();
                File.WriteAllBytes(path, tex.EncodeToPNG());
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                UnityEngine.Object.DestroyImmediate(rt);
                UnityEngine.Object.DestroyImmediate(tex);
                EditorSettings.asyncShaderCompilation = prevAsync;
            }

            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw new IOException($"Screenshot was not written: {path}");
            return path;
        }

        static Bounds CalcBounds(GameObject root)
        {
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            if (renderers.Length == 0) return new Bounds(root.transform.position, Vector3.zero);
            var b = renderers[0].bounds;
            for (var i = 1; i < renderers.Length; i++) b.Encapsulate(renderers[i].bounds);
            return b;
        }

        /// <summary>
        /// async 処理を現在のスレッドで完了まで回す（プレイヤーループに依存しない）。
        /// </summary>
        static T RunSync<T>(Func<Task<T>> func, TimeSpan timeout)
        {
            var previous = SynchronizationContext.Current;
            var context = new PumpingSynchronizationContext();
            SynchronizationContext.SetSynchronizationContext(context);
            try
            {
                var task = func();
                var sw = Stopwatch.StartNew();
                while (!task.IsCompleted)
                {
                    if (!context.RunOne())
                        Thread.Sleep(1);
                    if (sw.Elapsed > timeout)
                        throw new TimeoutException($"Setup did not finish within {timeout.TotalSeconds}s");
                }
                while (context.RunOne()) { }
                return task.GetAwaiter().GetResult();
            }
            finally
            {
                SynchronizationContext.SetSynchronizationContext(previous);
            }
        }

        sealed class PumpingSynchronizationContext : SynchronizationContext
        {
            readonly Queue<(SendOrPostCallback callback, object state)> m_Queue = new();

            public override void Post(SendOrPostCallback d, object state)
            {
                lock (m_Queue) m_Queue.Enqueue((d, state));
            }

            public override void Send(SendOrPostCallback d, object state)
            {
                d(state);
            }

            public bool RunOne()
            {
                (SendOrPostCallback callback, object state) item;
                lock (m_Queue)
                {
                    if (m_Queue.Count == 0) return false;
                    item = m_Queue.Dequeue();
                }
                item.callback(item.state);
                return true;
            }
        }
#endif
    }
}
