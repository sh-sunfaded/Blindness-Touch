using GLTFast;
using UnityEngine;

namespace MmdRuntime
{
    /// <summary>
    /// ロード済みモデルに付き、GltfImport（メッシュ・マテリアル等の所有者）をモデル破棄時に解放する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GltfImportHandle : MonoBehaviour
    {
        GltfImport m_Import;

        internal void Attach(GltfImport import)
        {
            m_Import = import;
        }

        void OnDestroy()
        {
            m_Import?.Dispose();
            m_Import = null;
        }
    }
}
