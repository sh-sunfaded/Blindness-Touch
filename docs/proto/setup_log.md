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

## 実装

- 位相: 移動中は `walkCycleHz`（既定 2.5 cycle/s）で進む。後退時は逆再生、その場回転中は強さ 0.5 で足踏み。停止時は強さを滑らかに 0 へ戻し、0 になったフレームで静止姿勢を復元する。
- ポーズ（phase 0.25 で左脚・右腕が最も前、0.75 でその逆）:
  - 脚 `左足D`/`右足D`: 前後に ±25°
  - 腕 `左腕-T`/`右腕-T`: 前後に ±30°（反対側の脚と同位相）
  - 上半身 `上半身`: 脚と逆位相のひねり ±5°
  - 上下動 `グルーブT`: 1 周期に 2 回、振幅 2 mm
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
