# セキュリティについて

## 脆弱性（安全に関わる不具合）を見つけたとき

公開の場所に書かずに、GitHub の「Security」タブの「Report a vulnerability」（非公開の報告）から送ってください。
https://github.com/enjoypclife/enjoypc-movies/security/advisories/new

直せたら、直した版と一緒にお知らせします。

## ふつうの不具合・質問・要望

GitHub の Issues に書いてください。https://github.com/enjoypclife/enjoypc-movies/issues
動画のファイル名・場所・画像など、人に見せたくないものは書かないでください。`data` フォルダーの `error.log` には、動画の場所が入ることがあります。貼る前に中を見て、消してください。

## このアプリの安全の考え方

- アプリのコードには、通信をする処理がありません（.NET・mpv・FFmpeg の部品には通信の機能がありますが、使っていません）。
- 元の動画を、動かさない・消さない・書き換えません。
- データベース・場面の画像は、アプリのフォルダーの `data`（書けないときは `%LOCALAPPDATA%\ENJOYPC MOVIES\data`）に置きます。
