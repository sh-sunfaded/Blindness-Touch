using UnityEngine;

namespace MmdRuntime
{
    /// <summary>
    /// P2 用スタブ：付与親（〜-T ボーンなど）の回転 × 影響率を自身に適用する骨格のみ。
    /// 現時点ではどこからも使われていない。
    /// </summary>
    public class GrantBone : MonoBehaviour
    {
        [SerializeField, Tooltip("付与親ボーン")]
        Transform source;

        [SerializeField, Tooltip("影響率（負値で逆回転）")]
        float rate = 1f;

        Quaternion m_SourceRest = Quaternion.identity;
        Quaternion m_SelfRest = Quaternion.identity;
        bool m_Captured;

        public void Setup(Transform grantSource, float grantRate)
        {
            source = grantSource;
            rate = grantRate;
            CaptureRest();
        }

        void Start()
        {
            if (!m_Captured) CaptureRest();
        }

        void CaptureRest()
        {
            m_SelfRest = transform.localRotation;
            m_SourceRest = source != null ? source.localRotation : Quaternion.identity;
            m_Captured = true;
        }

        void LateUpdate()
        {
            if (source == null) return;

            var delta = Quaternion.Inverse(m_SourceRest) * source.localRotation;
            transform.localRotation = m_SelfRest * Quaternion.SlerpUnclamped(Quaternion.identity, delta, rate);
        }
    }
}
