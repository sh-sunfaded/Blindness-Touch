using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace MmdRuntime
{
    /// <summary>付与表（tools/pmx_grants.py が PMX から書き出す JSON）。</summary>
    [Serializable]
    public class GrantTable
    {
        public float pmxVersion;
        public GrantEntry[] grants = Array.Empty<GrantEntry>();
    }

    /// <summary>付与 1 件：target の回転／移動に source の回転／移動 × rate を与える。</summary>
    [Serializable]
    public class GrantEntry
    {
        public string target;
        public string source;
        public float rate;
        public bool rotate;
        public bool move;
        public bool local;
        public bool afterPhysics;
        public int layer;
        public int pmxIndex;
    }

    /// <summary>
    /// 付与ボーン（P2）。モデルのルートに 1 つ付け、付与表の全件を PMX の変形順に LateUpdate で解決する。
    ///
    /// 約束：アニメーション（歩行など）は付与元ボーンだけを動かし、付与先ボーン（〜-T, 〜D, 〜M など）には書かない。
    /// 付与先は毎フレーム「静止姿勢 × 付与」で上書きされる出力専用のボーンとして扱う。
    ///
    /// GLB のボーンは静止時の向きがボーンごとに異なる（PMX は全ボーンが無回転）ため、
    /// 回転は「モデル空間の静止姿勢基準の差分」に直して受け渡す。移動はワールド差分を親空間へ戻して与える。
    /// 付与元が別の付与の付与先なら、先に解決された（付与込みの）値を使う。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GrantBone : MonoBehaviour
    {
        sealed class Link
        {
            public GrantEntry Entry;
            public Transform Target;
            public Transform Source;
            public Quaternion TargetRestLocal;
            public Quaternion TargetRestInModel;
            public Vector3 TargetRestPosition;
            public Quaternion SourceRestLocal;
            public Quaternion SourceRestInModel;
            public Vector3 SourceRestPosition;
        }

        readonly List<Link> m_Links = new();
        readonly List<string> m_MissingBones = new();

        /// <summary>ボーンが見つかり有効になった付与の数。</summary>
        public int ResolvedCount => m_Links.Count;

        /// <summary>付与表にあったがモデルに見つからなかったボーン名。</summary>
        public IReadOnlyList<string> MissingBones => m_MissingBones;

        public static GrantTable LoadTable(string jsonPath)
        {
            var table = JsonUtility.FromJson<GrantTable>(File.ReadAllText(jsonPath));
            if (table?.grants == null)
                throw new InvalidDataException($"Invalid grant table: {jsonPath}");
            return table;
        }

        /// <summary>
        /// 付与表を適用対象として登録する。モデルが静止姿勢のうちに呼ぶこと（静止姿勢をここで記録する）。
        /// </summary>
        public void Initialize(GrantTable table)
        {
            m_Links.Clear();
            m_MissingBones.Clear();

            var entries = new List<GrantEntry>(table.grants);
            // PMX の変形順：物理前 → 変形階層 → インデックス
            entries.Sort((a, b) =>
            {
                var c = a.afterPhysics.CompareTo(b.afterPhysics);
                if (c != 0) return c;
                c = a.layer.CompareTo(b.layer);
                return c != 0 ? c : a.pmxIndex.CompareTo(b.pmxIndex);
            });

            var modelInverse = Quaternion.Inverse(transform.rotation);
            foreach (var e in entries)
            {
                if (!e.rotate && !e.move) continue;

                var target = ModelLoader.FindBone(transform, e.target);
                var source = ModelLoader.FindBone(transform, e.source);
                if (target == null) AddMissing(e.target);
                if (source == null) AddMissing(e.source);
                if (target == null || source == null) continue;

                if (e.local)
                    Debug.LogWarning($"[GrantBone] local grant is not supported; treated as global: {e.target}", this);

                m_Links.Add(new Link
                {
                    Entry = e,
                    Target = target,
                    Source = source,
                    TargetRestLocal = target.localRotation,
                    TargetRestInModel = modelInverse * target.rotation,
                    TargetRestPosition = target.localPosition,
                    SourceRestLocal = source.localRotation,
                    SourceRestInModel = modelInverse * source.rotation,
                    SourceRestPosition = source.localPosition,
                });
            }

            if (m_MissingBones.Count > 0)
                Debug.LogWarning($"[GrantBone] bones not found: {string.Join(", ", m_MissingBones)}", this);
        }

        /// <summary>
        /// sourceName を付与元とする移動付与の率（複数あれば最初のもの）。無ければ 0。
        /// 例：グルーブ → グルーブM は 0.01 なので、グルーブを 1 動かすと体は 0.01 動く。
        /// </summary>
        public float GetMoveRate(string sourceName)
        {
            foreach (var link in m_Links)
            {
                if (link.Entry.move && link.Source.name == sourceName)
                    return link.Entry.rate;
            }
            return 0f;
        }

        void LateUpdate()
        {
            Solve();
        }

        /// <summary>全付与を変形順に解決する。エディットモードの検証から直接呼んでもよい。</summary>
        public void Solve()
        {
            foreach (var link in m_Links)
            {
                var e = link.Entry;

                if (e.rotate)
                {
                    // 付与元の回転差分（自身の静止フレーム）→ モデル空間の静止姿勢基準へ
                    var sourceDelta = Quaternion.Inverse(link.SourceRestLocal) * link.Source.localRotation;
                    var modelDelta = link.SourceRestInModel * sourceDelta * Quaternion.Inverse(link.SourceRestInModel);
                    var granted = ScaleRotation(modelDelta, e.rate);
                    link.Target.localRotation = link.TargetRestLocal
                                                * Quaternion.Inverse(link.TargetRestInModel) * granted
                                                * link.TargetRestInModel;
                }

                if (e.move)
                {
                    var sourceLocalDelta = link.Source.localPosition - link.SourceRestPosition;
                    var sourceParent = link.Source.parent;
                    var worldDelta = sourceParent != null
                        ? sourceParent.TransformVector(sourceLocalDelta)
                        : sourceLocalDelta;
                    worldDelta *= e.rate;

                    var targetParent = link.Target.parent;
                    link.Target.localPosition = link.TargetRestPosition +
                                                (targetParent != null
                                                    ? targetParent.InverseTransformVector(worldDelta)
                                                    : worldDelta);
                }
            }
        }

        /// <summary>回転を rate 倍する（負なら逆回転）。軸角で扱うので -1 はちょうど逆回転になる。</summary>
        static Quaternion ScaleRotation(Quaternion q, float rate)
        {
            q.ToAngleAxis(out var angle, out var axis);
            if (angle > 180f) angle -= 360f;
            if (Mathf.Abs(angle) < 1e-6f || float.IsNaN(axis.x) || float.IsInfinity(axis.x))
                return Quaternion.identity;
            return Quaternion.AngleAxis(angle * rate, axis);
        }

        void AddMissing(string boneName)
        {
            if (!m_MissingBones.Contains(boneName)) m_MissingBones.Add(boneName);
        }
    }
}
