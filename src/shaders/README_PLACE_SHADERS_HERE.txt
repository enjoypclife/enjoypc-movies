高画質化のシェーダーを、このフォルダーに置きます（git には入れません。配る ZIP には入れます）。
無いときは、その段（実写をくっきり／アニメをくっきり）が灰色になり、「標準」で再生できます。

実写をくっきり（FSR）：
  FSR.glsl                              （MIT、AMD。agyild の mpv 用の移植）

アニメをくっきり（Anime4K v4.0.1 の Mode A (Fast)。この順番で使います）：
  Anime4K_Clamp_Highlights.glsl
  Anime4K_Restore_CNN_M.glsl
  Anime4K_Upscale_CNN_x2_M.glsl
  Anime4K_AutoDownscalePre_x2.glsl      （Unlicense）
  Anime4K_AutoDownscalePre_x4.glsl      （Unlicense）
  Anime4K_Upscale_CNN_x2_S.glsl

ファイルの大きさ・SHA-256・ライセンスは docs/UPSCALE_PLAN.md の 5-1 にあります。
各ファイルの頭のライセンスの文は消さないでください。
