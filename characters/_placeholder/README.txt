本目录是可选的角色包示例位，用于说明目录结构；底座在没有角色包时会自行使用代码绘制的占位团子。

角色包目录结构（详细字段见仓库 README「角色包格式」与工程方案 §4.1）：

  characters/<packId>/
    character.json          包元信息：schemaVersion / id / displayName / author / version / standingHeightPx / anchor
    clips.json              动画清单：clips 下每个 clipId 的 file / category / frameWidth / frameHeight / cols / frameCount / durationsMs / loop 等
    clips/<clipId>.png      每个动画一条横向帧条（透明 PNG，底边中心为锚点）

必填最小集合：crawl（爬行）+ music×2 + toast×3 + result×6；其余类别可缺省并自动回退。

说明：

- 本目录不需要真实图片素材即可运行底座；占位团子由引擎代码绘制。
- 若要放置示例包，把 packId 目录放进 characters/ 并在设置项 activeCharacter 或 characters/active.txt 中指定。
- 请勿放入任何现有游戏 / 动漫 IP 素材；角色形象须为全新原创。

仓库已附带一份可直接加载的示例包 characters/sample_pack（帧条 180×240、共 20 段动画，
必填集合齐备），可用于验证换皮链路；正式角色包请另建 packId 目录，不要占用本目录名
（本目录名与内置占位包同名，不参与自动选包）。
