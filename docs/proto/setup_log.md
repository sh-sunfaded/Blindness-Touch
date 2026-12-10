# P0 セットアップ記録（平面を歩くモデル）

- 実施日: 2026-12-11
- Unity: 6000.3.28f1（URP テンプレート）
- 基点コミット: `2a4b11b`（main）

## 実施内容

| タスク | 内容 | 結果 |
|---|---|---|
| T0 | `docs/proto/` を作成。`.gitignore`（Unity テンプレート、`/Library/` 等を除外）は既存を確認のみ | 完了 |
| T1 | `sh-sunfaded/modelv6` の `assets/gltf/nui01.glb` を取得し `Assets/Models/nui01.glb` に配置（4,350,060 bytes、blob SHA `739de70c…` が modelv6 側と一致）。LFS 不使用 | 完了 |
| T2 | glTFast を `Packages/manifest.json` に追加（`com.unity.cloud.gltfast: 6.21.0`、`packages-lock.json` もエディタが解決して更新）。asmdef 2 件を作成 | 完了（下記「判断事項」参照） |
| T3 | P0 スクリプト実装（ロード・キー移動・カメラ追従・起動・バッチ検証） | 完了 |
| T4 | バッチモードでの起動確認 | `PROTO_BOOT_OK`、終了コード 0、スクショ生成 |

## 作成・変更ファイル

- `Assets/Models/nui01.glb`（+ `.meta`）
- `Assets/Scripts/MmdRuntime/MmdRuntime.asmdef` — name/rootNamespace=MmdRuntime、references=`glTFast`, `Unity.InputSystem`
- `Assets/Scripts/MmdRuntime/ModelLoader.cs` — `LoadAsync(string path)`（`GltfImport.Load` → `InstantiateMainSceneAsync`）、`FindBone(Transform, string)`
- `Assets/Scripts/MmdRuntime/GltfImportHandle.cs` — GltfImport の寿命をモデルに揃えて OnDestroy で Dispose
- `Assets/Scripts/MmdRuntime/WalkController.cs` — W/S・↑/↓ 前後移動 0.3 m/s、A/D・←/→ その場回転 90°/s、Y 固定、平面内（±0.75 m）にクランプ。`ApplySimpleWalk(float phase)` は空のスタブ
- `Assets/Scripts/MmdRuntime/GrantBone.cs` — P2 用スタブ（付与親の回転 × 影響率、未使用）
- `Assets/Scripts/Proto/Proto.asmdef` — name/rootNamespace=Proto、references=`MmdRuntime`
- `Assets/Scripts/Proto/Bootstrap.cs` — `BeforeSceneLoad` で起動し、最初のシーンのロード後に 平面(0.15,1,0.15)=1.5 m 角 → nui01 を原点に実寸ロード → カメラ（オフセット (0,0.4,-0.5)、モデル注視）→ `WalkController` 付与。平行光源が無ければ追加。シーンは空のままで動く
- `Assets/Scripts/Proto/FollowCamera.cs` — LateUpdate でモデルに追従
- `Assets/Scripts/Proto/BuildCheck.cs` — バッチ検証エントリ `Proto.BuildCheck.Run()`
- `Packages/manifest.json`, `Packages/packages-lock.json`
- `docs/proto/p0_boot.png`, `docs/proto/setup_log.md`（本ファイル）

## バッチ起動

NixOS 環境のため、エディタは Unity Hub の FHS 環境経由で起動した（素のバイナリは共有ライブラリ不足で起動しない）。

```
unityhub-fhs-env ~/Unity/Hub/Editor/6000.3.28f1/Editor/Unity \
  -batchmode -quit -projectPath <リポジトリ直下> \
  -executeMethod Proto.BuildCheck.Run -logFile -
```

ログ要点:

```
Unity Editor version:    6000.3.28f1 (8f082d2fe476)
com.unity.cloud.gltfast@6.21.0
[BuildCheck] model='nui01' renderers=1 bounds.center=(0.000, 0.071, 0.002) bounds.size=(0.093, 0.126, 0.077)
[BuildCheck] screenshot saved: <リポジトリ直下>/docs/proto/p0_boot.png
PROTO_BOOT_OK
```

- コンパイルエラー（`error CS`）・警告（`warning CS`）なし、例外・アセットインポート失敗なし、終了コード 0
- モデル高さ 0.126 m（実寸・スケール 1 のまま）
- ライセンス: 既存の認証で動作（起動直後に旧チャネルとのハンドシェイク失敗ログが出るが、直後に LicensingClient が再起動し entitlement 解決成功）

スクリーンショット: `docs/proto/p0_boot.png`（1280×720）。平面中央にモデル、近接やや見下ろし。モデルは +Z 向き（カメラからは背面が見える）。`WalkController` の前進方向はモデルの正面 (+Z)。

## 判断事項（指示からの差分）

1. **glTFast の版を 6.21.0 にした**: 本エディタで Package Manager が既定で入れる 6.14.1 では、`nui01.glb`（複数プリミティブのスキンメッシュ）のロードが `VertexBufferBones.ScheduleVertexBonesJob` で `InvalidOperationException`（ジョブ安全性違反: `SortAndNormalizeBoneWeightsJob`）になり失敗した。6.21.0 では該当箇所が修正済み（`GetUnsafeBufferPointerWithoutChecks`）であり、Unity 6000.0 以降対応のため採用。
2. **MmdRuntime.asmdef に `Unity.InputSystem` を追加**: プロジェクト設定が Input System のみ（`activeInputHandler: 1`）のため、旧 `UnityEngine.Input` は例外になる。`Keyboard.current` を使うのに必要。
3. **スクショは `ScreenCapture.CaptureScreenshot` ではなくカメラ → RenderTexture → PNG**: `-quit` 付き `-executeMethod` はメソッドから戻った時点で終了し、エディットモードでは Game ビューが描画されないため `CaptureScreenshot` はファイルを出力しない。代わりに約 3 秒カメラ描画を回し（シェーダー同期コンパイル有効化）、その後 RenderTexture を読み出して保存する。
4. **BuildCheck の async 処理は Run() 内で同期的に回す**: 同じく `-quit` 対策。専用 SynchronizationContext でポンプし、glTFast には `UninterruptedDeferAgent` を使う（既定の defer agent はエディットモードで `DontDestroyOnLoad` が失敗するため）。GLB はバイト列で `Load(byte[], Uri, ImportSettings)` に渡す。
5. 追加ファイル `GltfImportHandle.cs` / `FollowCamera.cs` を作成（GltfImport の解放と、LateUpdate 追従のため）。

## 未コミットのまま残したもの（今回の範囲外）

- `Assets/TutorialInfo/Icons/URP.png.meta` の削除: `URP.png` 本体がリポジトリに無いため、エディタ起動のたびに孤立 .meta が削除される。
- `ProjectSettings/ShaderGraphSettings.asset` の 1 行追加（`overrideShaderVariantLimit: 0`）: Shader Graph による設定の自動アップグレード。
- `Assets/Editor/HubForceResolve.cs`: テンプレート付属の自己削除スクリプト。対話起動でアイドルになると自身を削除する（バッチ `-quit` では削除されなかった）。

## 目視確認（人間）

エディタで任意のシーン（空でも可）を Play し、nui01 が 1.5 m 角の平面上を WASD/矢印キーで移動・回転できることを確認する。

---

# P1 歩行アニメーション（プロシージャル）

- 実施日: 2026-12-11
- 変更: `Assets/Scripts/MmdRuntime/WalkController.cs`（`ApplySimpleWalk(float phase)` を実装）、`Assets/Scripts/Proto/BuildCheck.cs`（歩行検証を追加）
- スクリーンショット: `docs/proto/p1_walk.png`（右真横から。左半分 = phase 0.25、右半分 = phase 0.75）

## ボーン調査（GLB のスキンウェイト集計）

メッシュを実際に変形させるのは D / -T 系のボーンで、元ボーンはウェイト 0 だった。

| 部位 | ウェイトを持つボーン | ウェイト 0（回しても見た目は変わらない） |
|---|---|---|
| 脚 | `左足D` / `右足D`（ひざD・足首D もウェイト 0） | `左足`, `左ひざ`, `左足首` … |
| 腕 | `左腕-T`, `左ひじ-T`（右も同様） | `左腕`, `左腕捩`, `左ひじ`, `左手首` |
| 体幹・頭 | `上半身`, `上半身2`, `下半身`, `頭-T` | `腰`, `首`, `首-T`, `頭` |
| 胴の親チェーン | （`センターM → センターT → グルーブM → グルーブT → 腰`、ウェイト 0 だが変形ボーンの祖先） | `センター`, `グルーブ`（子を持たない並列ボーン） |

元ボーン → D / -T ボーンへの付与は P2（GrantBone）の範囲なので、P1 ではウェイトを持つボーンを直接動かす。P2 で付与を入れる際は、歩行の駆動先を元ボーン（`左足`, `左腕` など）に切り替える。

> P2 で付与を実装し、歩行の駆動先を元ボーンに切り替えた（下記「P2」参照）。

## 実装

- 位相: 移動中は `walkCycleHz`（既定 2.5 cycle/s）で進む。後退時は逆再生、その場回転中は強さ 0.5 で足踏み。停止時は強さを滑らかに 0 へ戻し、0 になったフレームで静止姿勢を復元する。
- ポーズ（phase 0.25 で左脚・右腕が最も前、0.75 でその逆）:
  - 脚 `左足D`/`右足D`: 前後に ±25°
  - 腕 `左腕-T`/`右腕-T`: 前後に ±30°（反対側の脚と同位相）
  - 上半身 `上半身`: 脚と逆位相のひねり ±5°
  - 上下動 `グルーブT`: 1 周期に 2 回、振幅 2 mm
    - P3 で位相を修正：P1 では両足が最も開く phase 0.25/0.75 を中間立脚期と取り違えて体を最も高くしていた。現在は両脚支持期（0.25/0.75）に最も沈む（下記「P3」参照）
- 回転は「静止姿勢 × モデル空間の軸まわりの回転」として与えるので、ボーンごとのローカル軸の違い（MMD→glTF 変換由来）に依存しない。
- 肢の振り軸は、静止時の肢の向き d（ボーン → 子）と正面 f から `Cross(d, f)` で求める。上腕は静止時にほぼ真横（(-0.97, -0.22, 0.04)）を向いているため、左右軸ではなく上下軸まわりに振ることで前後に動く。
- 足 IK・付与・物理は使わない（P2/P3 の範囲）。

## 検証（バッチ）

```
[BuildCheck] rest: 左足D.x=-0.0147 右足D.x=0.0147 左上腕方向=(-0.97, -0.22, 0.04)
[BuildCheck] walk phase=0.25: 左足D rotated 25.0deg, knee dz=0.0027, 左ひじ dz=-0.0057
[BuildCheck] walk screenshot saved: <リポジトリ直下>/docs/proto/p1_walk.png
PROTO_WALK_OK
```

- 歩行用ボーン 6 本がすべて見つかること、phase 0.25 で左ひざが前（+Z）・左ひじが後ろ（-Z）に動くこと、強さ 0 で静止姿勢に戻ることを確認（どれかが崩れれば非 0 終了）。
- エディットモードではスキニングがプレイヤーループで更新されないため、撮影中だけ `SkinnedMeshRenderer.forceMatrixRecalculationPerRender` を有効にしている。
- 脚は胴体の下に短く出ているだけなので、±25° 振っても見た目の動きは数 mm 程度。

## 目視確認（人間）

Play して W/↑ で前進したとき、脚と腕が交互に振れ、体が上下すること。止まると静止姿勢に戻ること。S/↓ で逆再生、A/D でその場で足踏みすること。振り幅・周期は `WalkController` のインスペクタで調整できる。

---

# P2 付与ボーン

- 実施日: 2026-12-11
- 追加: `tools/pmx_grants.py`（PMX → 付与表 JSON）、`Assets/Models/nui01.grants.json`
- 変更: `Assets/Scripts/MmdRuntime/GrantBone.cs`（スタブ → 付与の解決）、`WalkController.cs`（駆動先を付与元へ）、`Proto/Bootstrap.cs`（付与表の読み込み）、`Proto/BuildCheck.cs`（付与の検証）

## 付与表

GLB（Blender glTF 出力）には付与情報が残っていないため、modelv6 の `nui_set/nui01.pmx` から書き出した（modelv6 は読み取りのみ）。

```
python3 tools/pmx_grants.py <modelv6>/nui_set/nui01.pmx Assets/Models/nui01.grants.json
```

全 30 件。PMX と GLB のボーン名は全件一致し、30 件すべて解決できる。主なもの:

| 付与先 | 付与元 | 種類 | 率 |
|---|---|---|---|
| `左足D` / `左ひざD` / `左足首D`（右も同様） | `左足` / `左ひざ` / `左足首` | 回転 | 1.0 |
| `左腕-T` | `左腕` | 回転 | 0.7 |
| `左ひじ-T` | `左ひじ` | 回転 | 0.2 |
| `腰キャンセル左` / `右` | `腰` | 回転 | -1.0 |
| `左肩C` / `右肩C` | `左肩P` / `右肩P` | 回転 | -1.0 |
| `首-T` / `頭-T` | `首` / `頭` | 回転 | 1.0 / 0.3 |
| `センターT` / `グルーブT` | `センター` / `グルーブ` | 回転 | 1.0 |
| `センターM` / `グルーブM` | `センター` / `グルーブ` | 移動 | 0.01 |
| `左目` / `右目` | `両目` | 回転＋移動 | 0.05 |
| `左目戻` / `右目戻` | `左目` / `右目` | 回転 | -0.2 |
| 足 IK 系（`左足ＩＫ-T` など） | `左足ＩＫ` など | 回転 1.0 / 移動 0.01 | |

ローカル付与フラグの付いた付与は無い（`GrantBone` は未対応で、あれば警告して通常の付与として扱う）。足 IK 系は付与の受け渡しだけで、IK の解決は行わない（P3 の範囲）。

## 実装（`GrantBone`）

- モデルのルートに 1 つ付けるコンポーネント。P0 のスタブ（ボーン 1 本ごと）から、付与表全件をまとめて解決する形に作り直した。付与元が別の付与の付与先になる連鎖（`左目` → `左目戻` など）があるため、PMX の変形順（物理前 → 変形階層 → インデックス）で LateUpdate にまとめて解決する。
- 約束: アニメーションは付与元だけを動かし、付与先（〜-T, 〜D, 〜M など）は毎フレーム「静止姿勢 × 付与」で上書きされる出力専用のボーンとして扱う。
- GLB のボーンは静止時の向きがボーンごとに違う（PMX は全ボーン無回転）。そのため回転は「モデル空間の静止姿勢基準の差分」に直してから率を掛けて渡す。率は軸角で掛ける（-1 はちょうど逆回転）。
- 移動付与は、付与元のローカル移動をワールド差分にし、率を掛けて付与先の親空間へ戻す。
- `Bootstrap` がモデル読み込み直後（静止姿勢のうち）に `nui01.grants.json` を読み、`WalkController` より先に付ける。

## P1 歩行の駆動先の切り替え

| 動き | P1 | P2 以降 | 見た目への伝わり方 |
|---|---|---|---|
| 脚 | `左足D` | `左足` | 付与 1.0 → ±25° のまま |
| 腕 | `左腕-T`（±30°） | `左腕`（±43°） | 付与 0.7 → 見た目 約 ±30° |
| 上下動 | `グルーブT` | `グルーブ` | 移動付与 0.01 → 駆動量を率で割って、見た目 2 mm のまま |
| 上半身 | `上半身` | `上半身` | 付与なし（そのまま） |

腕は GLB で `左腕` の子に `左ひじ` が無い（`左腕-T` 側にぶら下がる）ため、振り軸を決める肢の先端は名前（`左ひざ` / `左ひじ`）で指定する形にした。

## 検証（バッチ）

```
[BuildCheck] grants resolved 30/30
[BuildCheck] grant 左足→左足D: 30deg → 30.00deg (expected 30.0)
[BuildCheck] grant 左足→左足D: ひざD-ひざ のずれ変化 3.4E-009 m
[BuildCheck] grant 左腕→左腕-T: 30deg → 21.00deg (expected 21.0)
[BuildCheck] grant 左ひじ→左ひじ-T: 30deg → 6.00deg (expected 6.0)
[BuildCheck] grant 頭→頭-T: 30deg → 9.00deg (expected 9.0)
[BuildCheck] grant 腰→腰キャンセル: 上半身 20.00deg, 左足D 0.000deg
[BuildCheck] grant グルーブ→グルーブM (move): 0.00100 m
PROTO_GRANT_OK
[BuildCheck] walk phase=0.25: 左足D rotated 25.0deg, knee dz=0.0027, 左ひじ dz=-0.0058
PROTO_WALK_OK
```

- 付与元を戻すと、付与先がすべて静止姿勢に戻ることも確認（どれかが崩れれば非 0 終了）。
- 歩行は付与経由でも P1 と同じポーズになる（`p1_walk.png` を再生成、見た目は同じ）。

## 目視確認（人間）

Play して歩行が P1 と同じに見えること（脚・腕の振り、上下動）。Hierarchy で `頭` や `腰` を手で回すと、`頭-T` が 0.3 倍で付いてくること、腰を回しても脚の向きが変わらないこと。

---

# P3 足 IK

- 実施日: 2026-12-11
- 追加: `tools/pmx_ik.py`（PMX → IK 定義 JSON）、`Assets/Models/nui01.ik.json`、`Assets/Scripts/MmdRuntime/IkChain.cs`
- 変更: `tools/pmx_grants.py`（PMX 読み込みを IK・位置まで拡張。付与表の出力は不変）、`GrantBone.cs`（付与と IK を同じ変形順で解く）、`WalkController.cs`（足 IK で足を運ぶ）、`Proto/Bootstrap.cs`、`Proto/BuildCheck.cs`、`.gitignore`（`__pycache__/`）
- スクリーンショット: `docs/proto/p3_walk.png`（右真横・低い視点。左半分 = phase 0：左足を持ち上げて振り出し中、右半分 = phase 0.5：右足）

## IK 定義

```
python3 tools/pmx_ik.py <modelv6>/nui_set/nui01.pmx Assets/Models/nui01.ik.json
```

| IK ボーン | ターゲット | リンク（先端側から） | 反復 / 1 回の制限角 |
|---|---|---|---|
| `左足ＩＫ-T` / `右足ＩＫ-T` | `左足首` / `右足首` | `左ひざ`（MMD の X 軸 -180°〜-0.5°）、`左足`（制限なし） | 40 / 120° |
| `左つま先ＩＫ` / `右つま先ＩＫ` | `左つま先` / `右つま先` | `左足首`（制限なし） | 3 / 230° |

角度は PMX のまま（ラジアン、MMD 座標系）で書き出し、検算用に IK に関わるボーンの PMX 上の位置も書き出す。

## 座標系

MMD のモデルは正面 -Z・左 +X、この GLB は正面 +Z・左 -X。両者は Y 軸まわり 180° の関係（鏡映なし）で、軸 (x,y,z) → (-x,y,-z)。ひざの制限「MMD の X 軸 -180°〜-0.5°」はモデル空間の「+X 軸 0.5°〜180°」（すねが後ろへ曲がる向き）になる。バッチ検証で、PMX 上と Unity 上のボーン間の向き（足→つま先、左足→右足、足首→つま先）が一致することを確認している（dot = 1.0000）。

## 実装

- `IkChain`: MMD 方式の CCD。毎回リンクを静止姿勢から解き始める（IK 有効中は脚の FK 回転は使わない）。1 軸だけに制限のあるリンク（ひざ）は、その軸まわりだけ回るヒンジとして解く（回転面に射影して符号付き角を足し、制限内にクランプ）。それ以外の制限付きリンクはモデル空間のオイラー角でクランプする（このモデルには無い）。
- 小さいモデル（脚 約 1.15 cm）への対策: 自由リンクの回転軸は単位ベクトル同士の外積を自前で正規化する。`Vector3.normalized` は長さ 1e-5 未満をゼロにするため、そのままだと収束間際の回転が消えて股関節が回らなかった（静止時に 91 µm ずれた）。
- `GrantBone`: 付与と IK を PMX の変形順（物理前 → 変形階層 → インデックス、同じボーンでは付与 → IK）に並べて解く。足の場合は「`左足ＩＫ-T` の付与 → 足 IK（`左ひざ`・`左足` を回す）→ つま先 IK → `左足D`・`左ひざD`・`左足首D` への付与」の順になる。`IkEnabled = false` にすると IK のリンクを静止姿勢に戻し、以降は触らない（FK 用）。
- `WalkController`: 足 IK が使えるとき（既定 `useFootIk = true`）は脚を FK で振らず、`左足ＩＫ`/`右足ＩＫ` を動かして足先の軌道を作る。
  - 前後 ±5 mm（`footStride`）。振り出し中（左足は phase 0.75→0.25）だけ最大 3 mm 持ち上げる（`footLift`）。接地中は床の高さのまま後ろへ送られる。
  - `足ＩＫ` → `足ＩＫ-M` は移動付与 0.01 なので、駆動量はその率で割る（上下動のグルーブと同じ）。
  - 上下動は両脚支持期（両足が最も開く phase 0.25/0.75）に最も沈む（2 mm）。両足がそろう phase 0/0.5 で静止時の高さに戻る。沈むことで前後に開いた足にも届く（沈まないと脚の長さ 11.5 mm に対して前後 5 mm の足に届かない）。IK 定義が無い場合は P1 の FK の振りに戻る。
- このモデルでスキンウェイトを持つ脚のボーンは `足D` だけ（`ひざD`・`足首D` はウェイト 0）。IK の結果が見た目に出るのは太もも（`足D`）の向きだけで、ひざ・足首の曲がりそのものはメッシュに現れない。

## 検証（バッチ）

```
[BuildCheck] IK chains resolved 4/4
[BuildCheck] IK frame 左足→左つま先: dot=1.0000
[BuildCheck] IK frame 左足→右足: dot=1.0000
[BuildCheck] IK frame 左足首→左つま先: dot=1.0000
[BuildCheck] IK rest: error=6.0E-006 m, 左足D change=0.19deg
[BuildCheck] IK lift: error=6.0E-006 m, ひざ前方=0.00358 m, 左足D 45.3deg, つま先 error=2.8E-006 m
[BuildCheck] IK crouch: error=3.6E-006 m, ひざ前方=0.00275 m
[BuildCheck] IK unreachable: error=0.0050 m (finite=True)
PROTO_IK_OK
[BuildCheck] IK walk phase=0.25: 左足首 dz=0.0050 dy=-0.00001, 右足首 dz=-0.0050 dy=0.00001, IK error=1.7E-005 m; phase=0: 左足首 lift=0.0030 右足首 lift=0.00000, IK error=6.0E-006 m
PROTO_WALK_OK
```

- 静止: ひざの最小角 0.5° の分を股関節が 0.19° 回して吸収し、足首はゴールから 6 µm。
- 足を前上へ 3 mm: 届き、ひざは股関節–足首の線より前に出て曲がる。つま先 IK も追従。
- 体を 1.5 mm 沈める: 足首はゴールに残り、ひざが曲がる。
- 届かない（5 mm 下）: 脚が伸びきってゴールの方向を向き、値は壊れない。
- 歩行: phase 0.25 で両足が前後 ±5.0 mm に床の高さのまま届き、phase 0 で振り出し側だけ 3.0 mm 上がる。止めると元に戻る。
- 付与の検証（P2）は IK を止めて行い、FK の歩行（P1、`p1_walk.png`）も IK を止めて確認している。

## 目視確認（人間）

Play して前進したとき、足が交互に持ち上がって前に運ばれ、接地した足が床の高さのまま後ろへ送られること。両足が開くときに体が少し沈むこと。脚が短いので動きは数 mm。`WalkController` の `useFootIk` を外すと P1 の FK の振りに戻る。

注意: 接地した足は床に対しては滑る。脚が約 1.15 cm しかなく歩幅は 1 歩 1 cm 程度なので、移動速度 0.3 m/s に合わせるには毎秒十数歩が必要になる。歩行周期は見た目優先で 2.5 cycle/s のままにしてあり、接地中の足はモデルに対して約 0.05 m/s で後ろへ送られる一方、体は 0.3 m/s で進むため、床に対しては約 0.25 m/s で前へ滑る（ぬいぐるみが滑るように進む見た目）。床に足を固定するには、移動速度を下げるか歩行周期を上げる必要がある。
