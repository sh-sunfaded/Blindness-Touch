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
        public const string WalkScreenshotRelativePath = "docs/proto/p1_walk.png";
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

                VerifyGrants(model);
                Debug.Log("PROTO_GRANT_OK");

                VerifyWalk(model);
                Debug.Log("PROTO_WALK_OK");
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
            var tex = RenderCamera(cam, ShotWidth, ShotHeight);
            try
            {
                WritePng(tex, path);
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(tex);
            }
            return path;
        }

        /// <summary>
        /// P1：歩行用ボーンが全部見つかり、ポーズ適用でボーンが回ることを確認する。
        /// バッチ時は左脚前（phase 0.25）と右脚前（phase 0.75）を真横から撮って左右に並べ、p1_walk.png に保存する。
        /// </summary>
        static void VerifyWalk(GameObject model)
        {
            var walk = model.GetComponent<MmdRuntime.WalkController>();
            if (walk == null)
                throw new InvalidOperationException("WalkController is missing");
            var grant = RequireGrant(model);

            var resolved = walk.ResolvedBoneCount; // 静止姿勢をここで記録
            if (resolved != 6)
                throw new InvalidOperationException($"Walk bones resolved {resolved}/6");

            var leftLeg = MmdRuntime.ModelLoader.FindBone(model.transform, "左足D");
            var rightLeg = MmdRuntime.ModelLoader.FindBone(model.transform, "右足D");
            var leftArm = MmdRuntime.ModelLoader.FindBone(model.transform, "左腕-T");
            var leftElbow = MmdRuntime.ModelLoader.FindBone(model.transform, "左ひじ-T");
            var restLeftLeg = leftLeg.rotation;
            var restElbow = model.transform.InverseTransformPoint(leftElbow.position);
            Debug.Log($"[BuildCheck] rest: 左足D.x={leftLeg.position.x:F4} 右足D.x={rightLeg.position.x:F4} " +
                      $"左上腕方向={(leftElbow.position - leftArm.position).normalized:F2}");

            walk.PoseWeight = 1f;
            walk.ApplySimpleWalk(0.25f);
            grant.Solve();
            var legAngle = Quaternion.Angle(restLeftLeg, leftLeg.rotation);
            // 左脚が前に出ていれば、左足Dの子（ひざD）が股関節より前（+Z）に来る
            var knee = leftLeg.childCount > 0 ? leftLeg.GetChild(0) : null;
            var kneeForward = knee != null ? model.transform.InverseTransformPoint(knee.position).z
                                             - model.transform.InverseTransformPoint(leftLeg.position).z : 0f;
            // phase 0.25 は右腕が前・左腕が後ろ → 左ひじは後ろ（-Z）へ
            var elbowDz = model.transform.InverseTransformPoint(leftElbow.position).z - restElbow.z;
            Debug.Log($"[BuildCheck] walk phase=0.25: 左足D rotated {legAngle:F1}deg, knee dz={kneeForward:F4}, " +
                      $"左ひじ dz={elbowDz:F4}");
            if (legAngle < 1f || kneeForward <= 0f)
                throw new InvalidOperationException("Walk pose did not swing the left leg forward");
            if (elbowDz >= 0f)
                throw new InvalidOperationException("Walk pose did not swing the left arm backward");

            if (Application.isBatchMode)
            {
                var path = CaptureWalkSideBySide(model, walk, grant);
                Debug.Log($"[BuildCheck] walk screenshot saved: {path}");
            }

            walk.PoseWeight = 0f;
            walk.ApplySimpleWalk(0f);
            grant.Solve();
            var restoreError = Quaternion.Angle(restLeftLeg, leftLeg.rotation);
            if (restoreError > 0.01f)
                throw new InvalidOperationException($"Rest pose not restored ({restoreError:F3}deg)");
        }

        static MmdRuntime.GrantBone RequireGrant(GameObject model)
        {
            var grant = model.GetComponent<MmdRuntime.GrantBone>();
            if (grant == null)
                throw new InvalidOperationException("GrantBone is missing");
            return grant;
        }

        /// <summary>
        /// P2：付与表の全件が解決でき、代表的な付与が期待どおりに伝わること、元に戻すと静止姿勢に戻ることを確認する。
        /// </summary>
        static void VerifyGrants(GameObject model)
        {
            var grant = RequireGrant(model);
            var tableCount = MmdRuntime.GrantBone
                .LoadTable(Path.ChangeExtension(Path.Combine(Bootstrap.ProjectRoot, Bootstrap.ModelAssetPath), ".grants.json"))
                .grants.Length;
            Debug.Log($"[BuildCheck] grants resolved {grant.ResolvedCount}/{tableCount}");
            if (grant.ResolvedCount != tableCount || grant.MissingBones.Count > 0)
                throw new InvalidOperationException(
                    $"Grant bones missing: {string.Join(", ", grant.MissingBones)}");

            var root = model.transform;
            Transform Bone(string n) =>
                MmdRuntime.ModelLoader.FindBone(root, n) ?? throw new InvalidOperationException($"bone not found: {n}");

            // 付与先の静止姿勢（ワールド）を全部記録して、最後に戻ったか確認する
            var targets = new List<Transform>();
            foreach (var n in new[] { "左足D", "左ひざD", "左腕-T", "左ひじ-T", "頭-T", "首-T", "腰キャンセル左", "グルーブT", "グルーブM", "センターM" })
                targets.Add(Bone(n));
            var restRot = targets.ConvertAll(t => t.rotation);
            var restPos = targets.ConvertAll(t => t.position);

            var right = root.right;
            var up = root.up;

            // 回転付与 1.0：左足 → 左足D（ひざD の位置が ひざ と一致したまま動く）
            var kneeOffsetRest = Bone("左ひざD").position - Bone("左ひざ").position;
            ExpectRotationGrant(grant, Bone("左足"), Bone("左足D"), right, 30f, 30f);
            WithRotation(grant, Bone("左足"), right, 30f, () =>
            {
                var kneeOffset = Bone("左ひざD").position - Bone("左ひざ").position;
                var err = (kneeOffset - kneeOffsetRest).magnitude;
                Debug.Log($"[BuildCheck] grant 左足→左足D: ひざD-ひざ のずれ変化 {err:E1} m");
                if (err > 1e-5f) throw new InvalidOperationException($"左ひざD does not follow 左ひざ ({err})");
            });

            // 回転付与 0.7 / 0.2 / 0.3
            ExpectRotationGrant(grant, Bone("左腕"), Bone("左腕-T"), up, 30f, 21f);
            ExpectRotationGrant(grant, Bone("左ひじ"), Bone("左ひじ-T"), up, 30f, 6f);
            ExpectRotationGrant(grant, Bone("頭"), Bone("頭-T"), right, 30f, 9f);

            // 回転付与 -1.0：腰を回しても脚（左足D）のワールド回転は変わらない
            var legRest = Bone("左足D").rotation;
            var upperRest = Bone("上半身").rotation;
            WithRotation(grant, Bone("腰"), up, 20f, () =>
            {
                var legChange = Quaternion.Angle(legRest, Bone("左足D").rotation);
                var upperChange = Quaternion.Angle(upperRest, Bone("上半身").rotation);
                Debug.Log($"[BuildCheck] grant 腰→腰キャンセル: 上半身 {upperChange:F2}deg, 左足D {legChange:F3}deg");
                if (Mathf.Abs(upperChange - 20f) > 0.1f || legChange > 0.1f)
                    throw new InvalidOperationException("腰キャンセル does not cancel the hip rotation");
            });

            // 移動付与 0.01：グルーブを 0.1 上げると グルーブM（と体）は 0.001 上がる
            var groove = Bone("グルーブ");
            var grooveRest = groove.localPosition;
            var grooveM = Bone("グルーブM");
            var grooveMRest = grooveM.position;
            groove.position += up * 0.1f;
            grant.Solve();
            var lift = Vector3.Dot(grooveM.position - grooveMRest, up);
            Debug.Log($"[BuildCheck] grant グルーブ→グルーブM (move): {lift:F5} m");
            groove.localPosition = grooveRest;
            grant.Solve();
            if (Mathf.Abs(lift - 0.001f) > 1e-6f)
                throw new InvalidOperationException($"グルーブM move grant mismatch ({lift})");

            // すべて戻したら付与先も静止姿勢に戻る
            for (var i = 0; i < targets.Count; i++)
            {
                var a = Quaternion.Angle(restRot[i], targets[i].rotation);
                var d = (restPos[i] - targets[i].position).magnitude;
                if (a > 0.01f || d > 1e-6f)
                    throw new InvalidOperationException($"{targets[i].name} not restored ({a:F3}deg, {d:E1} m)");
            }
        }

        /// <summary>source をモデル空間の軸 axis まわりに deg 回し、target のワールド回転変化が expected° であることを確認する。</summary>
        static void ExpectRotationGrant(MmdRuntime.GrantBone grant, Transform source, Transform target,
                                        Vector3 axis, float deg, float expected)
        {
            var rest = target.rotation;
            WithRotation(grant, source, axis, deg, () =>
            {
                var got = Quaternion.Angle(rest, target.rotation);
                Debug.Log($"[BuildCheck] grant {source.name}→{target.name}: {deg:F0}deg → {got:F2}deg (expected {expected:F1})");
                if (Mathf.Abs(got - expected) > 0.1f)
                    throw new InvalidOperationException($"{target.name} grant mismatch ({got} vs {expected})");
            });
        }

        /// <summary>bone をワールド軸 axis まわりに deg 回して付与を解決し、check の後で元に戻す。</summary>
        static void WithRotation(MmdRuntime.GrantBone grant, Transform bone, Vector3 axis, float deg, Action check)
        {
            var restLocal = bone.localRotation;
            bone.rotation = Quaternion.AngleAxis(deg, axis) * bone.rotation;
            grant.Solve();
            try
            {
                check();
            }
            finally
            {
                bone.localRotation = restLocal;
                grant.Solve();
            }
        }

        static string CaptureWalkSideBySide(GameObject model, MmdRuntime.WalkController walk,
                                            MmdRuntime.GrantBone grant)
        {
            var cam = Camera.main;
            if (cam == null)
                throw new InvalidOperationException("Main camera not found");

            // モデルの右真横から近接、注視は腰〜脚の高さ
            var center = model.transform.position + Vector3.up * 0.045f;
            cam.transform.position = center + model.transform.right * 0.17f;
            cam.transform.LookAt(center);

            // エディットモードではスキニングがプレイヤーループで更新されないので、描画ごとに再計算させる
            var skins = model.GetComponentsInChildren<SkinnedMeshRenderer>(true);
            var prevForce = new bool[skins.Length];
            for (var i = 0; i < skins.Length; i++)
            {
                prevForce[i] = skins[i].forceMatrixRecalculationPerRender;
                skins[i].forceMatrixRecalculationPerRender = true;
            }

            const int half = ShotWidth / 2;
            var output = new Texture2D(ShotWidth, ShotHeight, TextureFormat.RGB24, false);
            try
            {
                var phases = new[] { 0.25f, 0.75f };
                for (var i = 0; i < phases.Length; i++)
                {
                    walk.ApplySimpleWalk(phases[i]);
                    grant.Solve();
                    var frame = RenderCamera(cam, half, ShotHeight);
                    try
                    {
                        output.SetPixels(i * half, 0, half, ShotHeight, frame.GetPixels());
                    }
                    finally
                    {
                        UnityEngine.Object.DestroyImmediate(frame);
                    }
                }
                output.Apply();

                var path = Path.Combine(Bootstrap.ProjectRoot, WalkScreenshotRelativePath);
                WritePng(output, path);
                return path;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(output);
                for (var i = 0; i < skins.Length; i++)
                    skins[i].forceMatrixRecalculationPerRender = prevForce[i];
                var follow = cam.GetComponent<FollowCamera>();
                if (follow != null) follow.Snap();
            }
        }

        static void WritePng(Texture2D tex, string path)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            File.WriteAllBytes(path, tex.EncodeToPNG());
            if (!File.Exists(path) || new FileInfo(path).Length == 0)
                throw new IOException($"Screenshot was not written: {path}");
        }

        /// <summary>カメラを RenderTexture に描画して読み出す（呼び出し側で破棄すること）。</summary>
        static Texture2D RenderCamera(Camera cam, int width, int height)
        {
            // シェーダーの非同期コンパイル中はプレースホルダ描画になるので、同期コンパイルにして数秒描画を回す。
            var prevAsync = EditorSettings.asyncShaderCompilation;
            EditorSettings.asyncShaderCompilation = false;

            var rt = new RenderTexture(width, height, 24, RenderTextureFormat.ARGB32);
            var tex = new Texture2D(width, height, TextureFormat.RGB24, false);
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
                tex.ReadPixels(new Rect(0, 0, width, height), 0, 0);
                tex.Apply();
                return tex;
            }
            catch
            {
                UnityEngine.Object.DestroyImmediate(tex);
                throw;
            }
            finally
            {
                cam.targetTexture = prevTarget;
                RenderTexture.active = prevActive;
                UnityEngine.Object.DestroyImmediate(rt);
                EditorSettings.asyncShaderCompilation = prevAsync;
            }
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
