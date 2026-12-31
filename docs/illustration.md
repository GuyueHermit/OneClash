# OneClash 插画与字体

首页采用项目委托人选定的彩铅稿。桌面把连接操作放在左半边。手机窄屏把电源键、状态和计时上下排列，右侧按原比例显示完整双马尾，发梢不加透明渐变。超大字体或文字空间不足时优先显示状态。深色模式使用独立配色，保留眼神、肤色和纸纹。原先的[水彩原稿](../assets/masters/Breeze.png)只作为项目素材保存。开关和字体选择都在外观设置里。

## 当前界面

[电脑](desktop.png) · [窄窗口](ui/study/compact.png) · [电脑深色](ui/study/dark.png) · [手机](phone.png) · [手机深色](ui/study/phone-dark.png) · [手机已连接](ui/study/online.png) · [320 dp 已连接](ui/study/tiny-online.png) · [平板](tablet.png)

手机优先给文字和触摸目标留空间。窄屏把电源键、连接状态、计时排成一列。绘图区域扣除这列和边距，再用宽高两个限制中更小的缩放比例绘制。图片放不下时隐藏，不切掉左侧头发，也不缩小系统设置的文字。

- Windows 从 1.8.0 起默认使用荆南麦圆体，OneClash 字标用 Fredoka。上方桌面截图来自 1.8.1。相比 [1.8.0 的深色界面](https://github.com/GuyueHermit/OneClash/blob/v1.8.0/docs/ui/study/dark.png)，手写字改用字体原有的常规笔画，以字号区分重点，让 Windows 自动选择文字平滑方式。需要等宽端口与配置编辑时，在「设置 → 外观与快捷操作 → 界面字体」选择「系统」。
- Android 1.8.1 沿用 1.7.1 起的字体方案。标题用资源圆体粗体，固定短标签用中等字重，OneClash 字标用 Nunito 800。三个本地子集共 158,280 字节。只用于已有字形的固定文本，节点名、用户输入、正文、数字和技术信息保留原来的字体与回退。选择「系统」即可恢复系统字体。见[许可和复现方法](../THIRD-PARTY.md#界面字体)。
- [操作图标](ui/study/icons.png)使用圆笔端、柔和色块和少量粉色。高风险操作沿用警示色与明确名称。装饰不拦截触摸和键盘焦点。
- [三态头像](status.png)与[托盘面板](tray.png)共用刘海、发饰和瞳色。小尺寸单独绘制，已连接时保留双眼高光和张开的小笑口。断开用闭眼，连接中用挤眼和波浪嘴。在明暗底色下分别验证 16、20、24、32 像素的实际图标与灰度差异。

## 1.8.1 发布验证

1.8.0 在 Windows 上给只有常规字重的荆南麦圆体加了模拟粗体，深色界面的小字容易出现笔画粘连。1.8.1 取消模拟加粗，解除整窗灰度抗锯齿设置，并缩短窄窗口节点页的搜索提示。系统字体仍保留原有字重。

- 在 100% 缩放的 Windows 窗口复现问题，检查明暗主题下的标题、侧栏、节点名、流量和端口。手写与系统两种字体各通过 24 组离线尺寸和位图 DPI 测试。另按 100%、125%、150% 和 200% 的布局 DPI 检查最窄窗口，节点搜索提示均能完整显示。
- [严格路由](recovery.md#windows-严格路由)移到「网络与恢复」的接入方式下方。新配置默认开启。检查了关闭、重新开启和保存，以及向旧版服务明确传递关闭状态。使用独立命名管道和回环替身，未更改日用机的路由或 DNS 策略。
- 从 1.7.0、1.7.1 和 1.8.0 升级的测试保留了固定端口、系统字体偏好、深色主题、规则、收藏和流量记录。TUN DNS 优化仍默认关闭。
- Android 正式版的版本码为 1008001。逐一比对四个架构包与 1.8.0 的内容，除签名和清单中的版本信息外，程序、内核、字体和其他资源均相同。本次未做 Android 或 Windows ARM64 真机测试。

## 同尺寸对照

下面是试排阶段的原生渲染，保留当时的裁切和文案，便于对照字重和画风。Windows 统一为 1140 × 744，Android 为 360 × 750 dp，使用同一组虚构节点、用量和错误输入。手机状态栏时间和焦点可能不同。

| 方案 | 字体与画面 | Windows | Android |
| --- | --- | --- | --- |
| A | 系统字和原水彩 | [概览](ui/study/w-a-home.png) · [节点](ui/study/w-a-nodes.png) · [订阅](ui/study/w-a-profiles.png) · [错误](ui/study/w-a-import-error.png) | [概览](ui/study/m-a-home.png) · [节点](ui/study/m-a-nodes.png) · [订阅](ui/study/m-a-profiles.png) · [错误](ui/study/m-a-issue.png) |
| B | 资源圆体、Nunito 和轻水彩 | [概览](ui/study/w-b-home.png) · [节点](ui/study/w-b-nodes.png) · [订阅](ui/study/w-b-profiles.png) · [错误](ui/study/w-b-import-error.png) | [概览](ui/study/m-b-home.png) · [节点](ui/study/m-b-nodes.png) · [订阅](ui/study/m-b-profiles.png) · [错误](ui/study/m-b-issue.png) |
| C | 糖圆体、Nunito 和彩铅 | [概览](ui/study/w-c-home.png) · [节点](ui/study/w-c-nodes.png) · [订阅](ui/study/w-c-profiles.png) · [错误](ui/study/w-c-import-error.png) | [概览](ui/study/m-c-home.png) · [节点](ui/study/m-c-nodes.png) · [订阅](ui/study/m-c-profiles.png) · [错误](ui/study/m-c-issue.png) |

| 保持其他条件不变 | 只换字 | 只换画 |
| --- | --- | --- |
| Windows | [B](ui/study/w-bf-home.png) · [C](ui/study/w-cf-home.png) | [B](ui/study/w-bi-home.png) · [C](ui/study/w-ci-home.png) |
| Android | [B](ui/study/m-bf-home.png) · [C](ui/study/m-cf-home.png) | [B](ui/study/m-bi-home.png) · [C](ui/study/m-ci-home.png) |

最后采用 B 的标题和字标、C 的彩铅轮廓。B 的状态字在小屏上笔画更清晰，C 的发丝分区和表情与托盘更接近。随后把短按钮改为中等字重，去掉重复说明，单独调整了新立绘在手机上的排布。上方正式版截图反映了这些改动。

## 生成记录

内置 imagegen 生成的静态 PNG。第一幅使用原先的宽幅插画与头像作参考，项目采用委托人回传的 [1705 × 923 透明原图](../assets/morning.png)，与彩铅稿 SHA-256 相同。[深色配色](../assets/night.png)以该图为唯一参考。两幅图的许可范围见[第三方说明](../THIRD-PARTY.md#界面图像)。

### 彩铅稿

输入顺序为 `assets/masters/Breeze.png`、`assets/mark.png`。原始提示词如下。

```text
Use case: style-transfer. Edit image 1 (OneClash's existing static banner cutout). Image 2 is a secondary reference for the bangs, simplicity, teal eyes and pink headset accents of its smaller icon. Produce one finished, isolated, wide landscape transparent RGBA illustration, about 1.85:1. Preserve the first picture's single character, teal twin ponytails swept out to the sides, tilted head and happy open smile, slim headset and mic, one raised hand softly cupping the earpiece on the viewer's right, tie, outfit, and second hand near tie. Keep anatomy clear. Recompose just a bit closer, chest up, eyes about 56% across, upper 1/3 height, hand near face entirely visible. Bottom of torso touches bottom of image, keep top of head, both headset clips and swept tails inside frame. Make cheek and chin a little shorter/rounder. Keep all detail legible at 290 x 160 px. Draw hair in a few bold graceful broad groups each side, no hair filigree. Reduce metallic specular highlights and tiny folds. No background or shadow plane, no paper behind, no halos, clouds, petals, extra objects, writing, UI, border or watermark. Real transparent pixels around silhouette and in gaps. Style C: crisp simplified colored pencil children's picture-book illustration, bold single dark teal pencil contour with a clear organic grain, even simpler than image 1. Friendly near-chibi 3/4 style with the round expressive face, large eyes, geometric hair masses and cheek stripes of image 2, but use the pose and full outfit from 1. Simplify each flowing ponytail to two or three very graphic brush shapes. Limited saturated mint, cyan, navy, warm cream, pink. Small colored pencil shading accents inside broad flat color fields, no hard white sticker edge, very few marks, almost no gradients.
```

### 深色配色

输入为 `assets/morning.png`。

```text
Use case: lighting-weather. Static illustration, an exact night colorway of the supplied user-approved cutout. Edit image 1 in place: ONLY change flat fill colors. Keep every contour, pose, framing and all shapes, thickness of strokes and dry toothy colored-pencil texture exactly as in this drawing. Lock the entire facial expression, pupils, side locks, cheek stripes and headset microphone, hands and natural fingers, precise shapes and positions of both ponytails, hair curl, sleeves and clothing. Exact same wide landscape shape, 1705 x 923, unchanged alpha silhouette. Preserve the naïve, simple, Japanese hand-sketched colored-pencil style with matte, grainy areas of even color. The picture will appear on a very dark teal background. Recolor the large mint fields of hair to medium clear turquoise, shadow flats of hair to peacock teal-blue, details on the outside-facing edges of hair to a fine cool teal pencil stroke for contrast. Shades should be subdued and crisp. Leave warm cream face and bright friendly teal eyes and three pink blush marks, flat coral ear clips and dark blue outlines. Cool light lavender shirt, matte muted navy sleeves. Absolutely NO glossy hair, oil painting, rendering, glow, gradients, shine, rim effects, extra highlights, shadows or texture changes. No white outline, labels, background, paper rectangle or border. Return a single PNG with real transparent background including all gaps.
```
