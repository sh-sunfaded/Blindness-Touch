using UnityEngine;
using UnityEngine.InputSystem;

namespace MmdRuntime
{
    /// <summary>
    /// WASD / 矢印キーで平面上を移動させる（P0）＋ プロシージャル歩行（P1）＋ 足 IK による足運び（P3）。
    /// W/S・↑/↓ で前後移動、A/D・←/→ でその場回転。Y は固定。
    /// プロジェクトは Input System のみ有効（activeInputHandler=1）なので Keyboard.current を使う。
    ///
    /// 歩行は MMD のモーションと同じく付与元のボーン（足 / 腕 / 上半身 / グルーブ）を動かし、
    /// スキンウェイトを持つ 足D / 腕-T / グルーブT・M へは <see cref="GrantBone"/>（P2）が付与で伝える。
    /// 付与率の分だけ見た目の振れは小さくなる（腕-T ← 腕 は 0.7、グルーブM ← グルーブ の移動は 0.01）。
    /// 足 IK（P3）が使えるとき（既定）は、脚を FK で振る代わりに 足ＩＫ ボーンを動かして足先の軌道を作り、
    /// 脚は <see cref="GrantBone"/> の IK が解く。
    /// 回転は「静止姿勢 × モデル空間の軸まわりの回転」として与えるので、ボーンごとのローカル軸の違いに依存しない。
    /// 肢の振り軸は静止時の肢の向き（肢の根元 → 先端ボーン）と正面から求める：下向きの脚は左右軸、真横に伸びた腕は上下軸。
    /// </summary>
    public class WalkController : MonoBehaviour
    {
        [Header("移動（P0）")]
        [SerializeField, Tooltip("移動速度 [m/s]")]
        float moveSpeed = 0.3f;

        [SerializeField, Tooltip("その場回転の速度 [deg/s]")]
        float turnSpeed = 90f;

        [SerializeField, Tooltip("移動可能範囲の半径（1.5 m 角平面なら 0.75）")]
        float areaHalfExtent = 0.75f;

        [SerializeField, Tooltip("モデルの正面が -Z を向いている場合に true")]
        bool modelFacesNegativeZ;

        [Header("歩行（P1）")]
        [SerializeField, Tooltip("歩行周期 [cycle/s]（1 周期 = 左右 1 歩ずつ）")]
        float walkCycleHz = 2.5f;

        [SerializeField, Tooltip("脚の前後振り幅 [deg]")]
        float legSwingDeg = 25f;

        [SerializeField, Tooltip("腕ボーンの前後振り幅 [deg]（腕-T へは 0.7 倍で付与されるので、見た目は約 30°）")]
        float armSwingDeg = 43f;

        [SerializeField, Tooltip("見た目の上下動（沈み込み）の振幅 [m]（1 周期に 2 回、両足が開いたときに最も低い）。グルーブの移動付与率で割って与える")]
        float bodyBob = 0.002f;

        [SerializeField, Tooltip("上半身のひねり [deg]（脚と逆位相）")]
        float upperTwistDeg = 5f;

        [SerializeField, Tooltip("その場回転中の歩行の強さ（0〜1）")]
        float turnStepWeight = 0.5f;

        [SerializeField, Tooltip("歩行ポーズの立ち上がり・戻りの速さ [1/s]")]
        float blendSpeed = 6f;

        [Header("足 IK（P3）")]
        [SerializeField, Tooltip("足 IK で足を運ぶ（IK 定義が無ければ FK の振りになる）")]
        bool useFootIk = true;

        [SerializeField, Tooltip("足先の前後の振れ幅 [m]（片側）")]
        float footStride = 0.005f;

        [SerializeField, Tooltip("振り出し時の足の持ち上げ [m]")]
        float footLift = 0.003f;

        [SerializeField] string leftFootIkBone = "左足ＩＫ";
        [SerializeField] string rightFootIkBone = "右足ＩＫ";

        [Header("駆動するボーン（付与元）")]
        [SerializeField] string leftLegBone = "左足";
        [SerializeField] string rightLegBone = "右足";
        [SerializeField] string leftArmBone = "左腕";
        [SerializeField] string rightArmBone = "右腕";
        [SerializeField] string upperBodyBone = "上半身";
        [SerializeField] string bobBone = "グルーブ";

        [Header("肢の先端（振り軸の向きを決める）")]
        [SerializeField] string leftLegTip = "左ひざ";
        [SerializeField] string rightLegTip = "右ひざ";
        [SerializeField] string leftArmTip = "左ひじ";
        [SerializeField] string rightArmTip = "右ひじ";

        float m_FixedY;
        float m_WalkPhase;
        float m_PoseWeight;
        bool m_PoseApplied;

        bool m_BonesCaptured;
        BoneRest m_LeftLeg, m_RightLeg, m_LeftArm, m_RightArm, m_UpperBody, m_Bob;
        BoneRest m_LeftFootIk, m_RightFootIk;
        float m_BobScale = 1f;    // 見た目の移動量 → 駆動ボーンの移動量
        float m_FootIkScale = 1f; // 同上（足ＩＫ → 足ＩＫ-M の移動付与）
        GrantBone m_Grant;
        bool m_IkActive;

        sealed class BoneRest
        {
            public Transform Bone;
            public Quaternion RestLocalRotation;
            public Quaternion RestRotationInModel; // モデルのルートから見た静止時の回転
            public Vector3 RestLocalPosition;
            public Vector3 SwingAxis;              // モデル空間：正の回転で肢先が前に出る軸
        }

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

        /// <summary>歩行ポーズの強さ（0 = 静止姿勢、1 = フル）。Update が入力に応じて更新する。</summary>
        public float PoseWeight
        {
            get => m_PoseWeight;
            set => m_PoseWeight = Mathf.Clamp01(value);
        }

        /// <summary>
        /// 足 IK で足を運ぶか。切り替えると脚・足 IK ボーンを静止姿勢に戻し、<see cref="GrantBone.IkEnabled"/> も合わせる。
        /// </summary>
        public bool UseFootIk
        {
            get => useFootIk;
            set
            {
                useFootIk = value;
                if (m_BonesCaptured) ApplyFootIkMode();
            }
        }

        /// <summary>実際に足 IK で動いているか（IK 定義と足ＩＫ ボーンが揃っているとき）。</summary>
        public bool FootIkActive
        {
            get
            {
                CaptureBones();
                return m_IkActive;
            }
        }

        /// <summary>静止姿勢を記録する。モデルが静止姿勢のうち（付与・IK を解く前）に呼ぶこと。Awake からも呼ばれる。</summary>
        public void Initialize()
        {
            CaptureBones();
        }

        /// <summary>見つかった歩行用ボーンの数（全 6 本）。</summary>
        public int ResolvedBoneCount
        {
            get
            {
                CaptureBones();
                var n = 0;
                if (m_LeftLeg != null) n++;
                if (m_RightLeg != null) n++;
                if (m_LeftArm != null) n++;
                if (m_RightArm != null) n++;
                if (m_UpperBody != null) n++;
                if (m_Bob != null) n++;
                return n;
            }
        }

        void Awake()
        {
            m_FixedY = transform.position.y;
            CaptureBones();
        }

        void OnValidate()
        {
            if (m_BonesCaptured) ApplyFootIkMode();
        }

        void Update()
        {
            var kb = Keyboard.current;

            float forward = 0f, turn = 0f;
            if (kb != null)
            {
                if (kb.wKey.isPressed || kb.upArrowKey.isPressed) forward += 1f;
                if (kb.sKey.isPressed || kb.downArrowKey.isPressed) forward -= 1f;
                if (kb.dKey.isPressed || kb.rightArrowKey.isPressed) turn += 1f;
                if (kb.aKey.isPressed || kb.leftArrowKey.isPressed) turn -= 1f;
            }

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
            }

            // 歩行の位相：後退時は逆再生、その場回転は足踏み
            var target = forward != 0f ? 1f : (turn != 0f ? turnStepWeight : 0f);
            m_PoseWeight = Mathf.MoveTowards(m_PoseWeight, target, blendSpeed * dt);
            var phaseDir = forward != 0f ? forward : (turn != 0f ? 1f : 0f);
            m_WalkPhase = Mathf.Repeat(m_WalkPhase + phaseDir * walkCycleHz * dt, 1f);

            // 強さ 0 になったフレームで一度だけ静止姿勢に戻し、以降は触らない
            if (m_PoseWeight > 0f || m_PoseApplied)
            {
                ApplySimpleWalk(m_WalkPhase);
                m_PoseApplied = m_PoseWeight > 0f;
            }
        }

        /// <summary>
        /// プロシージャル歩行のポーズを phase [0,1) と <see cref="PoseWeight"/> に応じて適用する。
        /// phase 0.25 で左脚が最も前・右腕が最も前、0.75 でその逆（両足が最も開く両脚支持期）。
        /// 上下動は 1 周期に 2 回で、両脚支持期に最も沈み、両足がそろう phase 0 / 0.5 で静止時の高さに戻る。
        /// 足 IK 時は左足が phase 0.75→0.25 で振り出し（持ち上げ）、0.25→0.75 で接地して後ろへ送られる。右足は半周期ずれ。
        /// </summary>
        public void ApplySimpleWalk(float phase)
        {
            CaptureBones();

            var w = m_PoseWeight;
            var s = Mathf.Sin(phase * 2f * Mathf.PI);
            var c = Mathf.Cos(phase * 2f * Mathf.PI);
            var up = Vector3.up;

            if (m_IkActive)
            {
                // 足先の軌道（モデルの前方・上方向）。脚の回転は IK が解く
                var forwardW = transform.TransformDirection(modelFacesNegativeZ ? Vector3.back : Vector3.forward);
                var upW = transform.up;
                SetOffset(m_LeftFootIk,
                    (forwardW * (footStride * s) + upW * (footLift * Mathf.Max(0f, c))) * (w * m_FootIkScale));
                SetOffset(m_RightFootIk,
                    (forwardW * (-footStride * s) + upW * (footLift * Mathf.Max(0f, -c))) * (w * m_FootIkScale));
            }
            else
            {
                // 正の角度で肢先が前に出る
                SetSwing(m_LeftLeg, legSwingDeg * s * w);
                SetSwing(m_RightLeg, -legSwingDeg * s * w);
            }

            // 腕は反対側の脚と同位相
            SetSwing(m_LeftArm, -armSwingDeg * s * w);
            SetSwing(m_RightArm, armSwingDeg * s * w);
            // 左脚が前のとき肩は右が前 → 上から見て左回り（負のヨー）
            SetRotation(m_UpperBody, up, -upperTwistDeg * s * w);

            // 両足が開く両脚支持期（phase 0.25/0.75）に最も沈む。IK では足は接地したまま、ひざが曲がって吸収し、
            // 開いた足にも届く。FK では脚の振りで上がる足先を下げる向きに働く
            var bob = -bodyBob * w * (0.5f - 0.5f * Mathf.Cos(phase * 4f * Mathf.PI));
            SetOffset(m_Bob, transform.up * (bob * m_BobScale));
        }

        void CaptureBones()
        {
            if (m_BonesCaptured) return;
            m_BonesCaptured = true;

            m_LeftLeg = Capture(leftLegBone, leftLegTip);
            m_RightLeg = Capture(rightLegBone, rightLegTip);
            m_LeftArm = Capture(leftArmBone, leftArmTip);
            m_RightArm = Capture(rightArmBone, rightArmTip);
            m_UpperBody = Capture(upperBodyBone, null);
            m_Bob = Capture(bobBone, null);

            m_LeftFootIk = Capture(leftFootIkBone, null);
            m_RightFootIk = Capture(rightFootIkBone, null);

            // グルーブ・足ＩＫ はスキンを持たず、移動付与（nui01 は 0.01）でだけ体・足に伝わる
            m_Grant = GetComponent<GrantBone>();
            m_BobScale = MoveScale(bobBone, m_Bob);
            m_FootIkScale = MoveScale(leftFootIkBone, m_LeftFootIk);

            ApplyFootIkMode();
        }

        float MoveScale(string sourceName, BoneRest bone)
        {
            var moveRate = m_Grant != null ? m_Grant.GetMoveRate(sourceName) : 0f;
            if (Mathf.Abs(moveRate) > 1e-6f) return 1f / moveRate;
            if (bone != null)
                Debug.LogWarning($"[WalkController] no move grant from {sourceName}; it is moved directly", this);
            return 1f;
        }

        /// <summary>足 IK の有無を決め、脚（FK）と足ＩＫ を静止姿勢に戻す。</summary>
        void ApplyFootIkMode()
        {
            m_IkActive = useFootIk && m_Grant != null && m_Grant.IkChainCount > 0
                         && m_LeftFootIk != null && m_RightFootIk != null;
            if (m_Grant != null) m_Grant.IkEnabled = m_IkActive;

            SetSwing(m_LeftLeg, 0f);
            SetSwing(m_RightLeg, 0f);
            SetOffset(m_LeftFootIk, Vector3.zero);
            SetOffset(m_RightFootIk, Vector3.zero);
        }

        BoneRest Capture(string boneName, string tipName)
        {
            var bone = ModelLoader.FindBone(transform, boneName);
            if (bone == null)
            {
                Debug.LogWarning($"[WalkController] bone not found: {boneName}", this);
                return null;
            }
            return new BoneRest
            {
                Bone = bone,
                RestLocalRotation = bone.localRotation,
                RestRotationInModel = Quaternion.Inverse(transform.rotation) * bone.rotation,
                RestLocalPosition = bone.localPosition,
                SwingAxis = ComputeSwingAxis(bone, tipName),
            };
        }

        /// <summary>
        /// 肢の向き d（ボーン → 先端ボーン）に対し、正の回転で肢先が正面 f へ動く軸 = Cross(d, f)。
        /// 先端が見つからない・肢が正面と平行な場合は左右軸にフォールバック（下向きの肢と同じ振り方）。
        /// GLB では 腕 の子に ひじ が無い（腕-T 側にぶら下がる）ため、先端は名前で指定する。
        /// </summary>
        Vector3 ComputeSwingAxis(Transform bone, string tipName)
        {
            var forward = modelFacesNegativeZ ? Vector3.back : Vector3.forward;
            var fallback = Vector3.Cross(Vector3.down, forward).normalized;
            if (string.IsNullOrEmpty(tipName)) return fallback;

            var tip = ModelLoader.FindBone(transform, tipName);
            if (tip == null)
            {
                Debug.LogWarning($"[WalkController] limb tip not found: {tipName}", this);
                return fallback;
            }

            var d = transform.InverseTransformVector(tip.position - bone.position);
            if (d.sqrMagnitude < 1e-12f) return fallback;
            var axis = Vector3.Cross(d.normalized, forward);
            return axis.sqrMagnitude > 1e-4f ? axis.normalized : fallback;
        }

        /// <summary>
        /// 肢を前後に振る（正で前）。
        /// </summary>
        static void SetSwing(BoneRest b, float deg)
        {
            if (b == null) return;
            SetRotation(b, b.SwingAxis, deg);
        }

        /// <summary>モデル空間の軸 modelAxis まわりに deg 回した姿勢を、静止姿勢基準で与える。</summary>
        static void SetRotation(BoneRest b, Vector3 modelAxis, float deg)
        {
            if (b == null) return;
            var delta = Quaternion.AngleAxis(deg, modelAxis);
            b.Bone.localRotation = b.RestLocalRotation
                                   * Quaternion.Inverse(b.RestRotationInModel) * delta * b.RestRotationInModel;
        }

        /// <summary>静止位置からワールドで worldOffset だけ動かす（付与で縮む分は呼び出し側で補正済み）。</summary>
        static void SetOffset(BoneRest b, Vector3 worldOffset)
        {
            if (b == null) return;
            var parent = b.Bone.parent;
            var localOffset = parent != null ? parent.InverseTransformVector(worldOffset) : worldOffset;
            b.Bone.localPosition = b.RestLocalPosition + localOffset;
        }
    }
}
