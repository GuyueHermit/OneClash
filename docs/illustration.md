# OneClash 插画与字体

首页采用项目委托人选定的彩铅稿。桌面把连接操作放在左半边。手机窄屏把电源键、状态和计时上下排列，右侧按原比例显示完整双马尾，发梢不加透明渐变。超大字体或文字空间不足时优先显示状态。深色模式使用独立配色，保留眼神、肤色和纸纹。原先的[水彩原稿](../assets/masters/Breeze.png)只作为项目素材保存。开关和字体选择都在外观设置里。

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
