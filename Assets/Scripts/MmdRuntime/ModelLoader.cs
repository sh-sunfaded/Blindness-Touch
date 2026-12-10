using System;
using System.IO;
using System.Threading.Tasks;
using GLTFast;
using UnityEngine;
using Object = UnityEngine.Object;

namespace MmdRuntime
{
    /// <summary>
    /// glTFast を使って GLB をランタイムロードする。
    /// モデルは実寸のまま（スケール 1）でインスタンス化し、Humanoid アバターは使わない。
    /// </summary>
    public class ModelLoader
    {
        readonly bool m_Uninterrupted;

        /// <param name="uninterrupted">
        /// true のとき、フレームをまたがずに一気に処理する <see cref="UninterruptedDeferAgent"/> を使う。
        /// エディットモード（バッチ検証など）では glTFast 既定の defer agent が
        /// DontDestroyOnLoad を呼んで失敗するため、true を指定すること。
        /// </param>
        public ModelLoader(bool uninterrupted = false)
        {
            m_Uninterrupted = uninterrupted;
        }

        /// <summary>
        /// GLB を読み込み、メインシーンをファイル名のルート GameObject の下にインスタンス化して返す。
        /// 失敗時は例外を投げる。
        /// </summary>
        public async Task<GameObject> LoadAsync(string path)
        {
            if (string.IsNullOrEmpty(path))
                throw new ArgumentException("path is null or empty", nameof(path));

            var fullPath = Path.GetFullPath(path);
            if (!File.Exists(fullPath))
                throw new FileNotFoundException("GLB not found", fullPath);

            // UnityWebRequest はエディットモードでは進まないため、バイト列で渡す。
            var data = File.ReadAllBytes(fullPath);

            var import = new GltfImport(deferAgent: m_Uninterrupted ? new UninterruptedDeferAgent() : null);
            var settings = new ImportSettings
            {
                AnimationMethod = AnimationMethod.None, // クリップなし。歩行はプロシージャル
                NodeNameMethod = NameImportMethod.Original, // ボーン名（日本語）をそのまま使う
            };

            var root = new GameObject(Path.GetFileNameWithoutExtension(fullPath));
            try
            {
                if (!await import.Load(data, new Uri(fullPath), settings))
                    throw new InvalidOperationException($"glTF load failed: {fullPath}");

                if (!await import.InstantiateMainSceneAsync(root.transform))
                    throw new InvalidOperationException($"glTF instantiate failed: {fullPath}");
            }
            catch
            {
                import.Dispose();
                DestroySafe(root);
                throw;
            }

            // GltfImport がメッシュ・マテリアル・テクスチャを所有するので、モデルと寿命を揃える。
            root.AddComponent<GltfImportHandle>().Attach(import);
            return root;
        }

        /// <summary>
        /// root 以下から名前が完全一致する Transform を深さ優先で探す（例: センター, 左足, 左足IK）。
        /// 見つからなければ null。
        /// </summary>
        public static Transform FindBone(Transform root, string name)
        {
            if (root == null || string.IsNullOrEmpty(name))
                return null;
            if (root.name == name)
                return root;

            for (var i = 0; i < root.childCount; i++)
            {
                var found = FindBone(root.GetChild(i), name);
                if (found != null)
                    return found;
            }
            return null;
        }

        static void DestroySafe(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Object.Destroy(obj);
            else Object.DestroyImmediate(obj);
        }
    }
}
