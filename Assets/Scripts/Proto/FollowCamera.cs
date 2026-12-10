using UnityEngine;

namespace Proto
{
    /// <summary>
    /// ターゲットをワールド固定オフセットから注視し、LateUpdate で追従する。
    /// </summary>
    public class FollowCamera : MonoBehaviour
    {
        [SerializeField] Transform target;
        [SerializeField] Vector3 offset = new Vector3(0f, 0.4f, -0.5f);
        [SerializeField] float lookHeight = 0.07f;

        public void Configure(Transform followTarget, Vector3 worldOffset, float targetLookHeight)
        {
            target = followTarget;
            offset = worldOffset;
            lookHeight = targetLookHeight;
        }

        /// <summary>即座にカメラを所定位置へ合わせる。</summary>
        public void Snap()
        {
            if (target == null) return;
            transform.position = target.position + offset;
            transform.LookAt(target.position + Vector3.up * lookHeight);
        }

        void LateUpdate()
        {
            Snap();
        }
    }
}
