# v1.0 を配るときの決まり（下調べ）

作った日：2026-12-15（調べただけ。コードは変えていない。ダウンロードもしていない）。
同じ日に、ユーザーがライセンスと配り方を決めた（0-1）。公開までにすることは 9 章。

> **ライセンス・特許の話は、一般的な説明で、専門家の確認ではありません。**
> 「確かでない」と書いたところは、公式の文で確かめられなかったところです。

> **2026-12-20 の追記**：1.1.1 から Microsoft Store 版（MSIX）も出す。ストア版の作り方は `packaging/作り方.md`。下の「Store は後にする」「Store の列」は、v1.0 のときの下調べと決まりの記録。

---

## 0. まとめ（先に結論）

- 今の ffmpeg・ffprobe・libmpv は、**どれも GPL の作り**（下の 1 章）。特に libmpv はアプリの中に読み込む（P/Invoke）ので、一般的な考え（FSF の説明）では、**アプリ全体を GPL と両立するライセンスにして、ソースを出す**必要がある。
- おすすめ：
  1. アプリのライセンスは **GPL-3.0-or-later**（4 章の A）。
  2. 配り方は **ZIP（持ち運びできる版）を GitHub の Releases に置く**。同じ場所にアプリのソースと、ffmpeg・mpv のソースの入手先（できれば写し）を置く。窓の杜・Vector からはそこを案内する（7 章）。
  3. Microsoft Store（MSIX）は、ZIP が落ち着いてからの 2 番目にする。
- 公開の前に、ユーザーの決まりどおり **code-check → 整合性のチェックと画面の確認 → release-check** を通す。リポジトリを公開にする前も release-check（今の `docs` には PC の名前などが書いてあるので、そのままでは出せない）。

### 0-1. 決まったこと（2026-12-15、ユーザーが決めた）

- アプリのライセンスは **GPL-3.0-or-later**（4 章の案 A）。
- アプリの**ソースを GitHub で公開する**。
- v1.0 は **ZIP（持ち運びできる版）を GitHub の Releases で配る**。Microsoft Store は後にする（7 章）。
- **ffmpeg と mpv のソースの写しも自分で置く**（入手先の案内だけにはしない）。
- 名前「ENJOYPC MOVIES」とアイコンの扱いは README に書く。
- まだ決めていないことは 8 章、公開までにすることは 9 章。
- **段階5b（2026-12-15）で、`LICENSE` などの文書・アイコン・ソースの写し・配る ZIP を作った**（9 章の最後「段階5b でしたこと」、結果は `docs/TEST_STAGE5B.md`）。**リポジトリは公開していない。**

---

## 1. 今使っているもの（ファイルを読んで確かめた）

**この章の表の大きさ・版は、段階5b で ffmpeg を共有 DLL 版（n9.1-36-g6a99270c64）に変える前の記録です。今の版・大きさは 9-1 と `THIRD-PARTY-NOTICES.txt`・`SOURCE.txt` を見てください。**

置き場所：リポジトリの隣の `ENJOYPC MOVIES-deps\`（`src/libs/` のものと中身が同じことを `cmp` で確かめた）。

| ファイル | 大きさ | どこのものか | 作り方（GPL か LGPL か） | 確かめた方法 |
|---|---|---|---|---|
| `ffmpeg.exe` | 173,186,560 バイト | BtbN の `ffmpeg-master-latest-win64-gpl.zip`（2026-12-13 の master） | **GPL v3 以上**。`--enable-gpl --enable-version3`。libx264・libx265 なども入っている。`--enable-nonfree` は無い（fdk-aac なし） | `ffmpeg -version` と `ffmpeg -L`。ZIP の中に `LICENSE.txt` がある |
| `ffprobe.exe` | 172,967,936 バイト | 同じ ZIP | 同上 | 同じ ZIP |
| `libmpv-2.dll` | 123,267,584 バイト | shinchiro の `mpv-dev-x86_64-20261210-git-afd386480c.7z`（GitHub の公開の大きさ 32,156,873 バイトと一致） | **GPL**（mpv v0.42.0-269-gafd386480。中に libx264・x265 の文字があり、GPL だけのライブラリが入っている）。中の FFmpeg は N-129782-ga08586ab6 | DLL の中の文字を読んだ。**7z の中にライセンスの文書が 1 つも無い**（`include` と DLL と `.dll.a` だけ） |

使い道（コードを読んだ）：

- ffmpeg：場面の画像を作るために、動画を読んで画像の生データを出すだけ（`VideoScannerService.cs`）。4K への書き出し（libx264 を使う）は v2 に回してあり、画面から呼ばれていない。→ **v1.0 では、エンコード（x264 など）は使っていない**。
- ffprobe：動画の情報を読む。
- libmpv：内蔵の再生。アプリの中に読み込む。

### 1-1. もとのライセンスの出どころ

- FFmpeg：[ffmpeg.org/legal.html](https://ffmpeg.org/legal.html)。FFmpeg は LGPL 2.1 以上だが、GPL の部品を使うと「FFmpeg 全体に GPL がかかる」。LGPL で使うための 18 の確認の一覧がある（`--enable-gpl` なしで作る、DLL でつなぐ、ソースを同じサーバーに置く、「情報」の画面と使用許諾に LGPL と書く、libx264 などの GPL のライブラリを使わない、など）。
- mpv：[mpv の Copyright](https://github.com/mpv-player/mpv/blob/master/Copyright)。mpv は全体で GPL 2 以上。`-Dgpl=false` で作ると LGPL 2.1 以上になれる（主に libmpv 向け）。ただし「つないだライブラリ（例：GPL で作った FFmpeg）でも最後のライセンスが変わる」と書いてある。
- BtbN の作り分け：[BtbN/FFmpeg-Builds](https://github.com/BtbN/FFmpeg-Builds)。`gpl`（全部入り）、`lgpl`（GPL だけのもの、特に libx264・libx265 が無い）、`-shared`（DLL に分けたもの）、版の枝（例：8.0）。Windows は 10 の 22H2 以上が対象。
- shinchiro：[mpv-winbuild-cmake](https://github.com/shinchiro/mpv-winbuild-cmake)。作る道具の一覧に x264・x265 がある。出来上がりのライセンスは README に書いていない（確かでない）。

---

## 2. ffmpeg・ffprobe・libmpv を一緒に配るときの条件

### 2-1. 今のまま（GPL の作り）で配る場合

一般的な説明（[GPL v3 の本文](https://www.gnu.org/licenses/gpl-3.0.html)・[GPL の FAQ](https://www.gnu.org/licenses/gpl-faq.html)）：

1. **ライセンスの文を同梱する**：GPL v3 の全文（ffmpeg）、GPL v2 の全文と mpv の Copyright（mpv）、そのほか中に入っているライブラリの文。shinchiro の 7z には文書が無いので、**自分で用意する**必要がある。
2. **ソースを出す**：配る実行ファイルとぴったり同じ版のソース。GPL v3 の 6 条では、実行ファイルと「同じ場所」でソースを手に入れられるようにする方法が書いてある（ほかの人のサーバーでもよいが、場所をはっきり示し、手に入る状態を保つ）。
   - BtbN の「master-latest」は毎日変わる。古い版がずっと残るかは**確かでない**。→ 配る版の ffmpeg のソース（コミット `e061d2c014` の tar）と、作るときの道具（BtbN のリポジトリのその日の版）の**写しを自分で置く**のが安全。
   - shinchiro の libmpv も同じ（mpv のコミット `afd386480`、作る道具のタグ `20261210`）。
   - 中に入っている数十のライブラリのソースまで全部置くべきかは、**確かでない**（厳密には「対応するソース」全部が対象と読める。多くの配布者は入手先の案内だけにしているが、それで足りるかは専門家の確認が要る）。
3. **アプリ自身**：libmpv はアプリの中に読み込む（動的リンク）。FSF の考えでは、GPL のライブラリと動的にリンクしたプログラムは全体で 1 つの作品になる → **アプリも GPL と両立するライセンスにし、ソースを出す**。ffmpeg.exe・ffprobe.exe は別のプログラムとして起動するだけ（コマンドとパイプ）なので、ふつうは「別の作品をまとめて配る」扱い（[FAQ：まとめて配る](https://www.gnu.org/licenses/gpl-faq.html#MereAggregation)）。
4. **アプリの中の部品のライセンス**：CommunityToolkit.Mvvm（MIT）、Microsoft.Data.Sqlite（MIT）、SQLitePCLRaw（Apache-2.0）、SQLite 本体（パブリックドメイン）、.NET（MIT。自己完結で配るとき）。Apache-2.0 は GPL v3 とは両立するが、GPL v2 だけとは両立しない。→ ffmpeg が GPL v3 なので、全体は **GPL v3** で考えるのがわかりやすい。

### 2-2. LGPL の作りに変える場合

- ffmpeg・ffprobe：BtbN の `lgpl`（または `lgpl-shared`）に変えればよい。v1.0 はエンコードを使わないので、困らない（v2 の書き出しは、Windows の Media Foundation や GPU のエンコーダーにするなどを考える）。
- libmpv：**LGPL の libmpv の、すぐ使える Windows 用の配布は見つからなかった**（確かでない）。自分で `-Dgpl=false` と LGPL の FFmpeg で作る必要がある。作業が大きい。
- LGPL でも、ソースを出す・ライセンスの文を同梱する・DLL を差し替えられるようにする、は要る（ffmpeg の 18 の確認の一覧）。
- → **アプリを GPL にしないで（ソースを出さずに）配りたいときだけ**、この道を考える。

### 2-3. 特許の心配

- 中には H.264・HEVC（H.265）・AAC などの動画・音声の読み書きの部品が入っている。これらには特許の集まり（パテントプール）がある。
- FFmpeg 自身は「特許のある方式を使っているかは分からない」「個人で使うなら心配はとても小さいが、商用の製品は問題になることがある」と書いている（[ffmpeg.org/legal.html](https://ffmpeg.org/legal.html)）。
- HEVC の Access Advance は「ユーザーがダウンロードする HEVC のソフトには、ふつうライセンスが要る。要らない場合もある。個別に問い合わせて」と書いている（[Access Advance の FAQ](https://accessadvance.com/faq/)）。Via LA の HEVC の取り組みは、2025-12-15 から Access Advance が受け継いだ（[Via LA](https://www.via-la.com/licensing/hevc)）。
- 無料のアプリで実際に問題になるかは**確かでない**。日本の無料ソフトでも ffmpeg を同梱するものは多いが、それは安全の保証ではない。
- 減らせること：LGPL の作りにすると、x264・x265（エンコーダー）は入らない。ただし読む部品（デコーダー）は残る。
- **心配なら専門家に相談する**。この文書では判断しない。

---

## 3. 高画質化のシェーダーを同梱するときの条件

詳しくは [`docs/UPSCALE_PLAN.md`](UPSCALE_PLAN.md) の 2 章・5 章。

| シェーダー | ライセンス | 同梱するときにすること |
|---|---|---|
| `FSR.glsl`（AMD FSR、agyild の移植） | MIT の文（AMD） | ファイルの頭の文を消さない。ライセンスの一覧にも書く |
| Anime4K（6 ファイル） | 4 つは MIT（bloc97）、`AutoDownscalePre_x2`・`x4` の 2 つは Unlicense（2026-12-15 にファイルの頭で確かめた。`UPSCALE_PLAN.md` の 5-1） | ZIP にライセンスのファイルが無いので、ファイルの頭の文を消さずに同梱し、一覧に MIT と Unlicense を分けて書く |
| ArtCNN（試すだけ） | MIT | 同上 |
| FSRCNNX（試すだけ） | LGPL 3.0 以上 | LGPL v3 と GPL v3 の全文を同梱。シェーダーは文字のファイルなので、ソースはファイルそのもの。変えたら変えたことを書く |
| ravu（今は使わない） | LGPL 3 | 同上 |

---

## 4. アプリ自身のライセンス

| 案 | 中身 | 良い点 | 困る点 |
|---|---|---|---|
| **A. GPL-3.0-or-later（おすすめ）** | アプリ全体を GPL v3 以上にして、ソースを公開する | 今の ffmpeg・libmpv（GPL）とぶつからない。説明が簡単。ライセンスの文が 1 つにまとまる | ソースを公開する。ほかの人が改造して配れる（名前「ENJOYPC MOVIES」やアイコンは別の扱いにできる。名前の使い方を README に書く） |
| B. 自分のコードは MIT（または Apache-2.0）、配る全体は GPL v3 | ソースの各ファイルは MIT。libmpv と一緒の実行ファイルは GPL v3 として配る | 自分のコードをほかのアプリにも自由に使える | 2 つのライセンスの説明がややこしい。結局ソースは公開する |
| C. ソースを出さない無料ソフト | 今の GPL の libmpv とは一緒に配れない（FSF の考えでは） | ソースを見せなくてよい | LGPL の libmpv を自分で作る必要がある（2-2）。それでも LGPL の条件は残る。作業が大きい |

---

## 5. 配る形の比べ

| | ZIP（持ち運びできる版） | インストーラー（Inno Setup など） | Microsoft Store（MSIX） |
|---|---|---|---|
| データの置き場所 | 今の作りそのまま：アプリのフォルダーの `data`。書けない場所（`Program Files` など）に置いたら `%LOCALAPPDATA%\ENJOYPC MOVIES\data` に自動で移る（`AppPaths`） | `Program Files` に入れると書けないので `%LOCALAPPDATA%`。**ユーザーごとの場所（`%LOCALAPPDATA%\Programs`）に入れると、アプリのフォルダーに書けてしまい、アンインストールで `data` が消えるおそれ**→ インストール版の印を見て、初めから `%LOCALAPPDATA%` を使う直しが要る | アプリのフォルダー（`WindowsApps`）は書けない → `%LOCALAPPDATA%` に移る。ただし MSIX では、AppData への書き込みはパッケージ専用の場所に移される（[MSIX の仕組み](https://learn.microsoft.com/windows/msix/desktop/desktop-to-uwp-behind-the-scenes)）→ **アンインストールでデータ（DB・画像）も消える**（下調べのときの見込み。2026-12-20 に、ファイルの書き込みを移さない作り（`desktop6:FileSystemWriteVirtualization` を切り、`unvirtualizedResources`）にしたので、ストア版のデータは本当の `%LOCALAPPDATA%\ENJOYPC MOVIES\data` に入り、アンインストールしても残る） |
| 更新のしかた | 新しい ZIP を前の版のとなりの別のフォルダーに広げ、初めて起動したときに前の版の `data` を移す（1.1 から。9-2 の「更新のしかた」）。アプリは通信しないので、更新のお知らせは出さない | 新しいインストーラーを実行 | Store が自動で更新 |
| ffmpeg などの同梱 | `libs` に入れるだけ。当時の見込みは約 470MB（今の rc4 は、ZIP は約 187.6MiB。9-2） | 同じ | パッケージに入れる（上限 25GB）。子のプロセスとして ffmpeg を起動するのは、ふつうの desktop アプリとしてできる（確かでない。試す） |
| 署名 | しないと、初めて起動するとき「Windows によって PC が保護されました」が出る（SmartScreen） | 同じ。Store に EXE で出すなら、**信頼された CA の署名が必須** | **Store が署名し直す**ので、自分の証明書は要らない（[MSIX の要件](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msix/app-package-requirements)） |
| 審査で問題になりそうな点 | なし（窓の杜・Vector は編集部の確認・ウイルスの確認がある） | Store に EXE で出す場合：署名、黙ってインストールできること、版ごとに変わらない URL、インストール中にダウンロードしないこと（[ポリシー 10.2.9](https://learn.microsoft.com/windows/apps/publish/store-policies)、[EXE の申請](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/create-app-submission)） | Win32・Desktop Bridge のアプリは**プライバシーポリシーの URL が必ず要る**（ポリシー 10.5.1）。「使用許諾の文」の欄（1 万字まで）がある。年齢区分（IARC）の質問。GPL と Store 自身の条件がぶつからないかは**確かでない**（2022 年に、オープンソースのアプリを作者自身が出すのは認めると Microsoft が説明している：[Windows Central](https://www.windowscentral.com/microsoft/microsoft-removes-restrictions-on-generally-free-and-open-source-apps-in-microsoft-store)） |

補足：

- 署名の費用：Microsoft の Azure Artifact Signing（旧 Trusted Signing）は、**個人は米国とカナダだけ**（[クイックスタート](https://learn.microsoft.com/azure/artifact-signing/quickstart)）。日本の個人は、民間の証明書（OV など）を買うことになる（値段は確かでない。年に数万円ほどと言われる）。
- .NET：今は「.NET 10 のデスクトップ ランタイム」が要る作り。ZIP では、**自己完結（ランタイムを同梱）**にすると、ユーザーが別に入れなくてよい（大きさは数十 MB 以上増える。確かでない。作って測る）。.NET 10 は LTS（長くサポートされる版）で、2028 年 11 月まで（[.NET のサポート方針](https://dotnet.microsoft.com/platform/support/policy/dotnet-core)）。
- 対応 OS：BtbN の ffmpeg は Windows 10 22H2 以上。説明書にも「Windows 10 22H2・Windows 11（64 ビット）」と書く。
- 大きさを減らす案（試して決める）：ffmpeg を `gpl-shared`（または `lgpl-shared`）にすると、ffmpeg.exe と ffprobe.exe が同じ DLL を使うので、今の 2 つ合わせて約 346MB より小さくなるはず（確かでない）。コードを変えずに `libs` に置くだけで動くはず（確かでない）。また、master ではなく**版の枝（リリースの版）**にすると、同じものを後から手に入れやすく、ソースの写しも作りやすい。

---

## 6. 公開のときに要る文書

| 文書 | 中身 | 置き場所 |
|---|---|---|
| 説明書（`README.txt` と英語の `README.en.txt`、GitHub の `README.md` と `README.en.md`） | 何をするアプリか・動作環境（Windows 10 22H2 / 11、64 ビット。GPU があると高画質化が使える）・入れ方（ZIP を広げるだけ）・消し方（フォルダーを消す。`%LOCALAPPDATA%\ENJOYPC MOVIES` に移っていればそこも）・データの置き場所・元の動画を変えないこと・問い合わせ先 | ZIP の中・GitHub |
| アプリのライセンス（`LICENSE`） | GPL v3 の全文（4 章で A にした場合） | ZIP の中・リポジトリ |
| ほかのソフトのライセンスの一覧（`THIRD-PARTY-NOTICES.txt` と `licenses\` フォルダー） | FFmpeg（GPL v3）・mpv（GPL v2 以上・Copyright）・mpv に入っている主なライブラリ・シェーダー（MIT／LGPL）・NuGet の部品（MIT／Apache-2.0）・SQLite（パブリックドメイン）・.NET（MIT） | ZIP の中・リポジトリ |
| ソースの入手先（`SOURCE.txt`） | アプリのソース（GitHub のタグ）、ffmpeg と mpv の正確な版（コミット）と、ソースの写しの場所 | ZIP の中・Releases |
| プライバシーの説明 | **通信をしない**（コードに通信の部品が無いことを確かめた）。データベースに入るもの（動画の場所・名前・長さ・場面の画像・再生の位置と回数・お気に入りなどの印・タグ・メモ）と、動かなかったときの記録 `error.log`（登録できなかった動画の場所が入ることがある）は、PC の中の `data` だけ。外に送らない | 説明書の中・サイト（Store に出すなら URL が必須） |
| 変更の記録（`CHANGELOG`） | 版ごとの変更 | ZIP の中・Releases |
| 「情報」の画面（アプリの中） | 版・ライセンス・使っているソフト（FFmpeg・mpv など）の名前と、ライセンスの一覧を開くボタン | アプリ（設定の「このアプリについて」に足した。1.1.1 でプライバシーポリシーを開くボタンも足した） |

出す先ごとのメモ：

- **GitHub**：リポジトリを公開にする前に release-check（今の `docs` には PC の名前・フォルダーの場所などがある。テスト用の動画は git に入っていない）。Releases に ZIP・ソースの写し・ハッシュ（SHA-256）を置く。
- **窓の杜**：編集部が選ぶ。作者の自薦はメールで送れる（ソフト名・概要・版・公開日・作者名・紹介ページとダウンロードページの URL など）。返事や掲載の約束はない（[窓の杜の作者向けの案内](https://forest.watch.impress.co.jp/info/sakusya/sakusya1.html)）。
- **Vector**：作者の登録をして申請する。必要な文書（説明書の形など）は、作者向けのガイド（PDF）に書いてあるが、**今回は読み取れなかった（確かでない）**。登録の前に [Vector の作者向けのページ](https://www.vector.co.jp/swauth/) を読む。
- **Microsoft Store**：プライバシーポリシーの URL・使用許諾の文・画面の画像・1:1 のロゴ・年齢区分の質問。

---

## 7. おすすめの配り方（1 つ）

**v1.0 は「ZIP（持ち運びできる版）を GitHub の Releases に置く」。**

理由：

1. 今のデータの置き場所の作り（アプリのフォルダーの `data`）がそのまま使える。直しが要らない。
2. 消すのも簡単（フォルダーを消す）。データが勝手に消えない。
3. GitHub の Releases なら、実行ファイルと**同じ場所にソースを置ける**（GPL の条件を満たしやすい）。
4. 窓の杜・Vector の文化（ZIP の無料ソフト）に合う。
5. 署名の費用がかからない（代わりに SmartScreen の注意が出る。説明書に「詳細情報 → 実行」を書く）。

その後：

- **v1.1 以降で Microsoft Store（MSIX）**を考える。良い点は、無料の署名・自動の更新・SmartScreen が出ないこと。その前に、「アンインストールでデータが消える」の説明か、データを書き出す機能、プライバシーポリシーのページが要る。
- インストーラー（EXE）は、署名の費用と `data` の置き場所の直しが要るので、今は作らない。

---

## 8. まだ決めていないこと（ユーザーに聞く）

1. ~~アプリのライセンス~~ → A（GPL-3.0-or-later）に決まり（0-1）。
2. ~~配り方~~ → ZIP を GitHub の Releases（v1.0）、Store は後、に決まり（0-1）。
3. ~~ソースの写し~~ → 自分で置く、に決まり（0-1）。
4. ~~ffmpeg を `gpl-shared` の版の枝に変えるか~~ → 変えた（n9.1-36-g6a99270c64。段階5b。2 つで約 346MB → 約 196MB）。
5. 9 章の F の「公開までに決めること」。

---

## 9. v1.0 の公開までにすること（2026-12-15 に作った一覧）

順番は、だいたい A → F。ファイルを作るのは段階4より後の作業で、この文書を書いた時点では**どれもまだしていない**。

### A. アプリのライセンスと名前

| # | すること | メモ |
|---|---|---|
| A-1 | リポジトリの一番上に `LICENSE`（GPL v3 の全文）を置く | 文は [gnu.org の GPL v3](https://www.gnu.org/licenses/gpl-3.0.txt) をそのまま使う（書き換えない） |
| A-2 | 「GPL v3 か、それより新しい版」であることを書く | `LICENSE` だけでは「v3 だけ」か「v3 以上」かがわからないので、README とソースの頭に書く。ソースの各ファイルの頭に `// SPDX-License-Identifier: GPL-3.0-or-later` を入れるのが一般的（入れるかは作業のときに決める） |
| A-3 | README に名前とアイコンの扱いを書く | 例：「改造したものを配るときは、ENJOYPC MOVIES という名前とアイコンを使わず、別の名前にしてください」。GPL v3 の 7 条は、商標などの名前の使い方を許さない条件を足すことを認めている（一般的な説明で、専門家の確認ではない） |
| A-4 | アイコンのライセンスを決める | 今のリポジトリにはアプリのアイコンのファイルが無い。作ってリポジトリに入れると、ふつうは GPL で配ることになる。アイコンだけ別の扱いにしたいなら、そのことを README と一覧に書く（できるかは**確かでない**） |
| A-5 | 著作者の名前と年を決める | `LICENSE` の下や README に「Copyright (C) 2026 ＜作者の名前＞」。本名でなく作者名でよい。→ **enjoypclife** に決まり（2026-12-15、ユーザーが決めた）。`Copyright (C) 2026 enjoypclife` |

### B. ffmpeg と mpv のソースの写し

| # | すること | メモ |
|---|---|---|
| B-1 | 配る ffmpeg・libmpv の版を決めて固定する | 8 章の 4（版の枝・`gpl-shared` にするか）を先に決める。決めたら、その版の ZIP・7z の SHA-256 をこの文書に残す |
| B-2 | ffmpeg のソースの写しを作る | 配る版の FFmpeg のコミットのソース（例：今の版なら `e061d2c014`）と、その日の BtbN の作る道具（リポジトリの写し） |
| B-3 | mpv のソースの写しを作る | mpv のコミット（今の版なら `afd386480`）のソースと、shinchiro の作る道具のタグ（今の版なら `20261210`）の写し |
| B-4 | 中に入っているほかのライブラリのソースをどうするか決める | libmpv・ffmpeg の中には数十のライブラリ（x264・x265 など）が入っている。全部の写しを置くべきかは**確かでない**（2-1 の 2）。作る道具が取ってくるソースをまとめて置けば確実だが、大きい |
| B-5 | 写しを置く場所 | ZIP と**同じ GitHub の Release** に、別のファイルとして置く（GPL v3 の 6 条の「同じ場所」）。1 ファイルの大きさの上限は、置く前に GitHub の説明で確かめる（**確かでない**） |
| B-6 | `SOURCE.txt` を書く | アプリのソースのタグ、ffmpeg・mpv の版（コミット）、写しのファイル名と SHA-256、入手先の URL |

### C. ほかのソフトのライセンスの一覧

| # | すること | メモ |
|---|---|---|
| C-1 | `THIRD-PARTY-NOTICES.txt` を書く | 名前・版・ライセンス・入手先を 1 つずつ。FFmpeg（GPL v3 以上）、mpv（GPL v2 以上）、シェーダー（FSR＝MIT、Anime4K＝MIT と Unlicense、同梱するなら FSRCNNX＝LGPL v3 以上・ArtCNN＝MIT）、CommunityToolkit.Mvvm（MIT）、Microsoft.Data.Sqlite（MIT）、SQLitePCLRaw（Apache-2.0）、SQLite（パブリックドメイン）、.NET（MIT。自己完結で配るとき） |
| C-2 | `licenses\` フォルダーに全文を置く | GPL v3・GPL v2・LGPL v2.1・LGPL v3・MIT（著作者ごと）・Apache-2.0・Unlicense、FFmpeg の `LICENSE.txt`、mpv の `Copyright` |
| C-3 | libmpv の中のライブラリの一覧を作る | shinchiro の 7z にはライセンスの文書が無い。作る道具の一覧から、入っているライブラリとライセンスを書き出す（作業が多い。**どこまで要るかは確かでない**） |
| C-4 | NuGet の部品の NOTICE を確かめる | Apache-2.0 の部品に `NOTICE` のファイルがあれば、それも同梱する |

### D. ZIP の中身

| # | すること | メモ |
|---|---|---|
| D-1 | ZIP に入れるものを決める | アプリ、`libs`（ffmpeg・ffprobe・libmpv）、`shaders`（FSR と Anime4K の 6 つ。重い段は実機で決めたときだけ）、`README.txt`、`LICENSE`、`THIRD-PARTY-NOTICES.txt`、`licenses\`、`SOURCE.txt`、`CHANGELOG` |
| D-2 | 入れないもの | `.pdb`、`data`（DB・場面の画像）、テストの動画、作業のログ |
| D-3 | .NET を同梱するか（自己完結）を決める | 5 章の補足。作って大きさを測ってから決める |
| D-4 | アプリの中の「情報」の画面 | 版・GPL-3.0-or-later・使っているソフトの名前と、ライセンスの一覧を開くボタン（コードの作業。6 章） |
| D-5 | Release に ZIP の SHA-256 を書く | |

### E. ソースを公開する前

| # | すること | メモ |
|---|---|---|
| E-1 | 公開するリポジトリの中身を release-check で調べる | 今の `docs` には PC の名前・フォルダーの場所・画面の大きさ・GPU などが書いてある。**今の中身だけでなく、git の歴史（前のコミット）にも残っている** |
| E-2 | 歴史をどうするか決める | 案：(1) 歴史を書き換えて消す、(2) 公開用に新しいリポジトリを作り、きれいにした中身を 1 つ目のコミットとして入れる。(2) の方が間違いが少ない（どちらにするかはユーザーが決める） |
| E-3 | コミットの名前とメールを確かめる | 今のコミットは、リポジトリの設定の名前と、公開しても困らない形のメール（`example.invalid` のもの）だった。公開用のリポジトリでも同じにする |
| E-4 | 公開しないものが入っていないか | `testdata/videos`・`src/libs`・`src/shaders` は `.gitignore` で git の外。`docs/design` の画像に個人の情報が無いかも見る |

### F. 公開の流れと、公開までに決めること

- 流れ（ユーザーの決まり）：**code-check → 整合性のチェック → 画面の確認（パソコンとスマホの幅）→ release-check → GitHub のリポジトリを公開・Release を作る**。remote の追加・push・公開は、そのとき改めてユーザーの OK をもらう。
- 公開までに決めること（2026-12-15、ユーザーがおすすめどおりに決めた）：
  1. ffmpeg の版の枝・`gpl-shared`（8 章の 4、B-1）→ **正式な版の枝の `gpl-shared` に変える**。ダウンロードの前に、ファイル名・URL・大きさを伝えてユーザーの OK をもらう。
  2. .NET を同梱するか（D-3）→ **同梱する（自己完結）**。大きさを測って記録する。
  3. アイコンの扱い（A-4）と、著作者の名前（A-5）→ **アイコンは Claude が簡単なものを作り、アプリと同じ GPL で配る**。著作者の名前は enjoypclife（2026-12-15、ユーザーが決めた）。
  4. ほかのライブラリのソースをどこまで置くか（B-4・C-3）→ **ffmpeg と mpv の、配る版と同じソースと、作る道具（BtbN・shinchiro）の写しを置く**。中の数十のライブラリ全部の写しまでは置かない（これで十分かは確かでない）。
  5. git の歴史の扱い（E-2）→ **(2) 公開用に新しいリポジトリを作る**（`docs/PUBLISH_GITHUB_SECURITY.md`）。
  6. 問い合わせ先 → **GitHub の Issues と、非公開の脆弱性の報告（SECURITY.md）**。メールアドレスは出さない。
- 段階5の分け方：5a 残りの直しと「情報」の画面 → code-check、5b 配る ZIP（文書・ソースの写し・.NET 同梱）、5c ZIP を別の PC で試す、5d 整合性・画面の確認・安全の確認・release-check・公開（push と公開はそのとき OK をもらう）。
- 説明・サイト・画像の見本には、ほかの人が権利を持つ動画（testdata のアニメなど）を使わない。見本の動画は自分で作るか、権利のはっきりした素材にする。

### 9-1. 段階5b でしたこと（2026-12-15）

詳しい結果・SHA-256 は `docs/TEST_STAGE5B.md`。

- **ffmpeg**：正式な版の枝 9.1 の `gpl-shared`（`ffmpeg-n9.1-36-g6a99270c64-win64-gpl-shared-9.1.zip`、BtbN の autobuild-2026-12-15-12-47）に変えた（B-1）。ffmpeg.exe・ffprobe.exe・DLL の合計は約 196MB（前は約 346MB で、約 150MB 減）。場面の画像の結果は、前の ffmpeg とバイトまで同じ。
- **libmpv**：今の版（`mpv-dev-x86_64-20261210-git-afd386480c.7z`）のまま固定。SHA-256 を記録した。
- **ソースの写し**（B-2・B-3・B-4 の決めたところまで）：ffmpeg 9.1 のソース、mpv `afd386480`、libmpv の中の FFmpeg `a08586ab6`、shinchiro と BtbN の作る道具。`ENJOYPC MOVIES-deps\release\`（git の外）。SHA-256 は `SOURCE.txt`。B-5（Release に置く）は 5d。
- **文書**（A-1〜A-3・A-5・B-6・C-1・C-2・C-4・D-1・D-2）：`LICENSE`、`THIRD-PARTY-NOTICES.txt`、`licenses\`、`SOURCE.txt`、`README.txt`・`README.md`、`CHANGELOG.md`、`SECURITY.md`。C-3（libmpv の中のライブラリの一覧）は、まだ 1 つずつ確かめていない（`THIRD-PARTY-NOTICES.txt` にそう書いた）。C-4：NuGet に `NOTICE` のファイルは無かった。
- **アイコン**（A-4）：Claude が自分で描いた `src/Assets/app.ico`。アプリと同じ GPL で配る。
- **ソースの頭**（A-2）：23 の .cs に SPDX と著作者を入れた。
- **ZIP**（D-3・D-5）：.NET 同梱（自己完結、win-x64）。`ENJOYPC_MOVIES-1.0.0-win-x64.zip` は 194,813,696 バイト（約 186MiB）、SHA-256 `53df220eced734a582092b1083b62ca2544f6469e42d4f75f7e15d870a848fdb`（git の外。**当時の記録**。いまの ZIP の大きさと SHA-256 は 9-2 の rc4 を見る）。
- 置き換えたこと：`<<GITHUB_URL>>` を `https://github.com/enjoypclife/enjoypc-movies` にした（`README.txt`・`SOURCE.txt`・`SECURITY.md`。2026-12-17）。
- 5d の前に確かめること：`LICENSE` が gnu.org の文と同じか、BtbN の autobuild の作る道具のコミット、ZIP の最終版を通しで動かす（5c で VM など）。

### 9-2. 配る ZIP の作り方（tools\make-release.ps1）

ZIP は手で作らず、このスクリプトで作る（PowerShell。管理者の権限は要らない）。先に `src\libs`（ffmpeg・ffprobe・DLL・libmpv-2.dll）と `src\shaders` を置いておく。

```powershell
.\tools\make-release.ps1 -Suffix rc4
```

- `-Suffix` を付けると ZIP の名前の終わりに `-rc3` などが付く（付けなければ `ENJOYPC_MOVIES-1.0.0-win-x64.zip`）。`-OutDir` で出力先を変えられる（初めは、リポジトリの中の `release-out\`。git には入らない）。
- やること：publish（Release・win-x64・自己完結・ReadyToRun）→ `LICENSE`・`THIRD-PARTY-NOTICES.txt`・`SOURCE.txt`・`README.txt`・`CHANGELOG.md`（`CHANGELOG.txt` として）・`licenses\` を入れる → ZIP → 大きさと SHA-256 を出す。
- 最後に、`.pdb` が 0 個か・文書が CRLF か・`<<GITHUB_URL>>` が残っていないか・`data` が入っていないかを確かめ、だめなら警告を出す。`<<GITHUB_URL>>` の警告は、リポジトリを作って URL を入れるまで出る（9-1）。
- ZIP のいちばん上のフォルダーは、版の番号入り（`ENJOYPC_MOVIES-<版>-win-x64/`）のままにする。
- **更新のしかた（2026-12-18 に決めた。1.1 から）**：1.0 の README の「同じフォルダーに上書き」は、版入りのフォルダー名と合わず、「すべて展開」では別のフォルダーができて、新しい版が空の一覧で始まっていた。上書きは、要らなくなった DLL が残る・開いたままだと一部だけ新しくなる、という困りごともある。そこで次のようにした（ユーザーが「起動のときに聞く」「移す」を選んだ）。
  - 新しい版は、前の版のとなりの**別のフォルダー**に広げる（上書きしない）。
  - 新しい版を初めて起動したとき（exe のとなりの `data` に `library.db` も `settings.json` もまだ無いとき。「いいえ」と答えると `settings.json` ができるので、もう聞かない）、`PreviousDataMover`（`src/Services/PreviousDataMover.cs`）が、exe のフォルダーの親と、その 1 つ上を 2 段まで見て、`ENJOYPC_MOVIES.exe` と `data\library.db` があり、exe の版がこの版より古いフォルダーを探す。見つかったら「移しますか」と聞き、「はい」で `data` を丸ごと名前の付け替えで移す（同じドライブだけ。場面の画像の場所は DB に `data` からの相対で入っているので、そのまま使える）。前の版のフォルダーには `DATA_MOVED.txt` を置く。
  - 同じ版・新しい版のフォルダーは案内しない（わざとライブラリを分けて並べている人のデータを取らないため）。ちがうドライブも案内しない。書けない場所（Program Files など）に置いたときは、どの版も `%LOCALAPPDATA%` の同じ `data` を使うので聞かない。
  - 前の版を開いたままだと移せない。そのときは何も変えずに案内を出して閉じる（次の起動でまた聞く）。
  - 聞かれないときの手での移し方は、README の「更新のしかた」。
  - 1.1.0 で足したこと（2026-12-18、code-check の直し）：確かめの窓の初めの選択は「いいえ」（Enter で移さない）。この版のフォルダーを中に含むフォルダー（新しい版を前の版の中に広げたとき）は候補にしない。
- **1.1.1**（2026-12-20）：`ENJOYPC_MOVIES-1.1.1-win-x64.zip` は 196,811,568 バイト（約 187.7MiB）、SHA-256 `8cd8e16f097cb7e213bffae71b34f383a63e7352c02cb9a4a8f2ffa843329ed9`、ファイル 313 個（1.1.0 と同じ数。置き場所：`release-out\`、git の外）。Microsoft Store 版（MSIX）と同じ中身。作り直したら、こことサイトの `movies-release.ts` を直す。
- **1.1.0**（2026-12-18）：`ENJOYPC_MOVIES-1.1.0-win-x64.zip` は 196,810,581 バイト（約 187.7MiB）、SHA-256 `6c9ff2557c988c1dc4a0683302d3d12aa736e56c19bd9d5052365b6eb8c2d9fc`、ファイル 313 個（1.0.0 より `README.en.txt` が 1 つ多い。置き場所：`release-out\`、git の外）。作り直したら、こことサイトの `movies-release.ts` を直す。
- 1.0.0 で公開した ZIP は 196,708,457 バイト、SHA-256 `9fc29ea6eeb7390912d706d8f5ba319b0b558ee4cadc88955c263ba1aa30097a`（GitHub の Release と同じ）。
- 中の並びは rc2・rc3・rc4 で同じ（ファイル 312 個。ファイルの名前の一覧が同じことを確かめた）。`README.md`・`SECURITY.md` は ZIP に入れない。
- rc4（2026-12-17。起動のときの監視フォルダーの見に行き・一括削除した動画の記録・DB の版 4）：196,708,420 バイト（約 187.6MiB）、SHA-256 `e4c1c30b2f1dcbe854aebe47b7c8fa7019b03bfdc3ffb69ad86edc9838f763f8`（置き場所：`ENJOYPC MOVIES-deps\release\`、git の外）。SHA-256 は、作り直すたびに変わるので、出た値をそのつど控える。
- rc3（2026-12-17。当時の記録）：196,671,631 バイト、SHA-256 `b70e8ecc8c2cb7cd6c04b44ccf98a32359759db3a1435f3974eca0c408e9d381`。
