using System;
using System.Collections.Generic;
using UnityEngine;

namespace MmdRuntime
{
    /// <summary>IK 定義（tools/pmx_ik.py が PMX から書き出す JSON）。角度は PMX のまま（ラジアン、MMD 座標系）。</summary>
    [Serializable]
    public class IkTable
    {
        public float pmxVersion;
        public IkEntry[] iks = Array.Empty<IkEntry>();
        public BonePosition[] positions = Array.Empty<BonePosition>();
    }

    [Serializable]
    public class IkEntry
    {
        public string bone;      // IK ボーン（その位置がゴール）
        public string target;    // ゴールに合わせるボーン（足首など）
        public int loop;
        public float limitAngle; // 1 回の回転の上限 [rad]
        public bool afterPhysics;
        public int layer;
        public int pmxIndex;
        public IkLinkEntry[] links = Array.Empty<IkLinkEntry>();
    }

    [Serializable]
    public class IkLinkEntry
    {
        public string bone;
        public bool hasLimit;
        public float[] min; // [rad]、MMD 座標系
        public float[] max;
    }

    [Serializable]
    public class BonePosition
    {
        public string name;
        public float[] position; // PMX 座標
    }

    /// <summary>
    /// MMD 方式の CCD IK 1 本（P3）。
    ///
    /// 角度制限は MMD 座標系から Unity のモデル空間へ変換して使う。MMD のモデルは正面 -Z・左 +X、
    /// この GLB は正面 +Z・左 -X なので両者は Y 軸まわり 180° の関係（鏡映なし）：軸 (x,y,z) → (-x,y,-z)。
    /// 1 軸だけに制限のあるリンク（ひざ）はその軸まわりだけ回るヒンジとして解く（直伸びで動けなくなるのを防ぐ）。
    ///
    /// 毎回リンクを静止姿勢から解き始める（リンクの FK 回転は IK 有効時には使わない）。
    /// </summary>
    public sealed class IkChain
    {
        sealed class Link
        {
            public Transform Bone;
            public Quaternion RestLocal;
            public Quaternion RestInModel;
            public Quaternion ParentRestInModel;
            public bool Hinge;
            public Vector3 HingeAxis; // モデル空間
            public float HingeMin, HingeMax; // [deg]
            public bool EulerLimit;
            public Vector3 EulerMin, EulerMax; // [deg]、モデル空間
        }

        readonly Transform m_Root;
        readonly Transform m_IkBone;
        readonly Transform m_Target;
        readonly Link[] m_Links;
        readonly int m_Loop;
        readonly float m_LimitDeg;

        public IkEntry Entry { get; }
        public string Name => Entry.bone;

        IkChain(IkEntry entry, Transform root, Transform ikBone, Transform target, Link[] links)
        {
            Entry = entry;
            m_Root = root;
            m_IkBone = ikBone;
            m_Target = target;
            m_Links = links;
            m_Loop = Mathf.Max(1, entry.loop);
            m_LimitDeg = entry.limitAngle * Mathf.Rad2Deg;
        }

        /// <summary>モデルが静止姿勢のうちに作ること。ボーンが欠けていれば null（missing に名前を追加）。</summary>
        public static IkChain Create(IkEntry entry, Transform root, List<string> missing)
        {
            var ok = true;
            Transform Find(string n)
            {
                var t = ModelLoader.FindBone(root, n);
                if (t == null)
                {
                    ok = false;
                    if (!missing.Contains(n)) missing.Add(n);
                }
                return t;
            }

            var ikBone = Find(entry.bone);
            var target = Find(entry.target);
            var modelInverse = Quaternion.Inverse(root.rotation);
            var links = new List<Link>();
            foreach (var le in entry.links)
            {
                var bone = Find(le.bone);
                if (bone == null) continue;

                var restInModel = modelInverse * bone.rotation;
                var link = new Link
                {
                    Bone = bone,
                    RestLocal = bone.localRotation,
                    RestInModel = restInModel,
                    ParentRestInModel = restInModel * Quaternion.Inverse(bone.localRotation),
                };
                if (le.hasLimit && le.min is { Length: 3 } && le.max is { Length: 3 })
                    SetLimit(link, ToModel(le.min, le.max));
                links.Add(link);
            }
            return ok ? new IkChain(entry, root, ikBone, target, links.ToArray()) : null;
        }

        /// <summary>MMD 座標系の角度制限 [rad] → モデル空間の [deg]（軸 (x,y,z) → (-x,y,-z) なので x, z は符号反転して入れ替え）。</summary>
        static (Vector3 min, Vector3 max) ToModel(float[] min, float[] max)
        {
            var lo = new Vector3(-max[0], min[1], -max[2]) * Mathf.Rad2Deg;
            var hi = new Vector3(-min[0], max[1], -min[2]) * Mathf.Rad2Deg;
            return (lo, hi);
        }

        static void SetLimit(Link link, (Vector3 min, Vector3 max) limit)
        {
            var (lo, hi) = limit;
            var free = 0;
            var axisIndex = -1;
            for (var i = 0; i < 3; i++)
            {
                if (!Mathf.Approximately(lo[i], hi[i]) || !Mathf.Approximately(lo[i], 0f))
                {
                    free++;
                    axisIndex = i;
                }
            }

            if (free == 1)
            {
                link.Hinge = true;
                link.HingeAxis = axisIndex == 0 ? Vector3.right : axisIndex == 1 ? Vector3.up : Vector3.forward;
                link.HingeMin = lo[axisIndex];
                link.HingeMax = hi[axisIndex];
            }
            else
            {
                link.EulerLimit = true;
                link.EulerMin = lo;
                link.EulerMax = hi;
            }
        }

        /// <summary>リンクを静止姿勢に戻す。</summary>
        public void ResetLinks()
        {
            foreach (var link in m_Links)
                link.Bone.localRotation = link.RestLocal;
        }

        /// <summary>CCD で解く。</summary>
        public void Solve()
        {
            ResetLinks();

            for (var iter = 0; iter < m_Loop; iter++)
            {
                for (var i = 0; i < m_Links.Length; i++)
                {
                    var link = m_Links[i];
                    var joint = link.Bone.position;
                    var toEffector = m_Target.position - joint;
                    var toGoal = m_IkBone.position - joint;
                    if (toEffector.sqrMagnitude < 1e-14f || toGoal.sqrMagnitude < 1e-14f) continue;

                    if (link.Hinge)
                        StepHinge(link, toEffector, toGoal);
                    else
                        StepFree(link, toEffector, toGoal);
                }

                if ((m_Target.position - m_IkBone.position).sqrMagnitude < 1e-14f)
                    break;
            }
        }

        /// <summary>ゴールまでの残り距離（検証用）。</summary>
        public float Error => (m_Target.position - m_IkBone.position).magnitude;

        void StepFree(Link link, Vector3 toEffector, Vector3 toGoal)
        {
            // モデルが小さい（脚 1 cm 程度）ので、外積は単位ベクトル同士でとり、自前で正規化する
            // （Vector3.normalized は長さ 1e-5 未満をゼロにするため、収束間際の回転が消える）
            var axis = Vector3.Cross(toEffector / toEffector.magnitude, toGoal / toGoal.magnitude);
            var sin = axis.magnitude;
            if (sin < 1e-7f) return;
            var angle = Mathf.Min(Vector3.Angle(toEffector, toGoal), m_LimitDeg);
            link.Bone.rotation = Quaternion.AngleAxis(angle, axis / sin) * link.Bone.rotation;

            if (link.EulerLimit)
            {
                var delta = ModelDelta(link);
                var e = delta.eulerAngles;
                for (var k = 0; k < 3; k++)
                    e[k] = Mathf.Clamp(Mathf.DeltaAngle(0f, e[k]), link.EulerMin[k], link.EulerMax[k]);
                SetModelDelta(link, Quaternion.Euler(e));
            }
        }

        void StepHinge(Link link, Vector3 toEffector, Vector3 toGoal)
        {
            // ヒンジ軸（モデル空間）→ ワールド：親の現在姿勢 × 親の静止姿勢の逆
            var parent = link.Bone.parent;
            var parentNow = parent != null ? parent.rotation : m_Root.rotation;
            var axisWorld = parentNow * Quaternion.Inverse(link.ParentRestInModel) * link.HingeAxis;

            var e = Vector3.ProjectOnPlane(toEffector, axisWorld);
            var g = Vector3.ProjectOnPlane(toGoal, axisWorld);
            if (e.sqrMagnitude < 1e-20f || g.sqrMagnitude < 1e-20f) return;

            var step = Mathf.Clamp(Vector3.SignedAngle(e, g, axisWorld), -m_LimitDeg, m_LimitDeg);
            var current = TwistAngle(ModelDelta(link), link.HingeAxis);
            var next = Mathf.Clamp(current + step, link.HingeMin, link.HingeMax);
            SetModelDelta(link, Quaternion.AngleAxis(next, link.HingeAxis));
        }

        /// <summary>リンクの回転差分（静止姿勢基準、モデル空間の軸で表したもの）。</summary>
        static Quaternion ModelDelta(Link link)
        {
            var local = Quaternion.Inverse(link.RestLocal) * link.Bone.localRotation;
            return link.RestInModel * local * Quaternion.Inverse(link.RestInModel);
        }

        static void SetModelDelta(Link link, Quaternion delta)
        {
            link.Bone.localRotation = link.RestLocal * Quaternion.Inverse(link.RestInModel) * delta * link.RestInModel;
        }

        /// <summary>q のうち axis まわりの回転角 [deg]（swing-twist 分解）。</summary>
        static float TwistAngle(Quaternion q, Vector3 axis)
        {
            var v = new Vector3(q.x, q.y, q.z);
            return Mathf.DeltaAngle(0f, 2f * Mathf.Atan2(Vector3.Dot(v, axis), q.w) * Mathf.Rad2Deg);
        }
    }
}
