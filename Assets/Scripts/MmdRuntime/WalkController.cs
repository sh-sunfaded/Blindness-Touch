using UnityEngine;
using UnityEngine.InputSystem;

namespace MmdRuntime
{
    /// <summary>
    /// WASD / 矢印キーで平面上を移動させる（P0）。
    /// W/S・↑/↓ で前後移動、A/D・←/→ でその場回転。Y は固定。
    /// プロジェクトは Input System のみ有効（activeInputHandler=1）なので Keyboard.current を使う。
    /// </summary>
    public class WalkController : MonoBehaviour
    {
        [SerializeField, Tooltip("移動速度 [m/s]")]
        float moveSpeed = 0.3f;

        [SerializeField, Tooltip("その場回転の速度 [deg/s]")]
        float turnSpeed = 90f;

        [SerializeField, Tooltip("移動可能範囲の半径（1.5 m 角平面なら 0.75）")]
        float areaHalfExtent = 0.75f;

        [SerializeField, Tooltip("モデルの正面が -Z を向いている場合に true")]
        bool modelFacesNegativeZ;

        float m_FixedY;
        float m_WalkPhase;

        public float MoveSpeed
        {
            get => moveSpeed;
            set => moveSpeed = value;
        }

        public bool ModelFacesNegativeZ
        {
            get => modelFacesNegativeZ;
            set => modelFacesNegativeZ = value;
        }

        void Awake()
        {
            m_FixedY = transform.position.y;
        }

        void Update()
        {
            var kb = Keyboard.current;
            if (kb == null) return;

            float forward = 0f, turn = 0f;
            if (kb.wKey.isPressed || kb.upArrowKey.isPressed) forward += 1f;
            if (kb.sKey.isPressed || kb.downArrowKey.isPressed) forward -= 1f;
            if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) turn += 1f;
            if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) turn -= 1f;

            var dt = Time.deltaTime;

            if (turn != 0f)
                transform.Rotate(0f, turn * turnSpeed * dt, 0f, Space.World);

            if (forward != 0f)
            {
                var facing = modelFacesNegativeZ ? -transform.forward : transform.forward;
                facing.y = 0f;
                facing.Normalize();

                var pos = transform.position + facing * (forward * moveSpeed * dt);
                pos.x = Mathf.Clamp(pos.x, -areaHalfExtent, areaHalfExtent);
                pos.z = Mathf.Clamp(pos.z, -areaHalfExtent, areaHalfExtent);
                pos.y = m_FixedY;
                transform.position = pos;

                m_WalkPhase = Mathf.Repeat(m_WalkPhase + forward * dt, 1f);
                ApplySimpleWalk(m_WalkPhase);
            }
        }

        /// <summary>
        /// P1 用スタブ：プロシージャル歩行（脚・腕の振り）を phase [0,1) に応じて適用する予定。
        /// </summary>
        public void ApplySimpleWalk(float phase)
        {
        }
    }
}
