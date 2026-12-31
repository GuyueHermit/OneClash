"""Rebuild the private UI subsets from local originals with fonttools 4.69.1.
Normal builds use the checked-in files. No network, installation or OS font edits.
See THIRD-PARTY.md for upstream versions and the original licenses.
"""
from hashlib import sha256
from pathlib import Path
import sys

from fontTools import subset
from fontTools.ttLib import TTFont
from fontTools.varLib.instancer import instantiateVariableFont


TITLES = (
    "概览节点订阅活动连接规则日志设置"
    "正在断开重连连接切换添加第一份订阅未连接已断开"
    "虚拟网卡已就绪本地端口已开启系统代理已开启正在恢复"
    "还没有订阅当前没有活动连接需要加载代理集合本组还没有收藏没有匹配的节点"
    "已阻止流量VPN 已连接正在调整网络正在读取配置配置未就绪先添加一份订阅"
)
WORDMARK = "OneClash"


def make(source, output, family, chars, filename, expected, notice):
    original = source / filename
    if sha256(original.read_bytes()).hexdigest() != expected:
        raise ValueError("Unexpected source file " + filename)
    font = TTFont(original, recalcTimestamp=False)
    if family == "OneClash Pebble":
        instantiateVariableFont(font, {"wght": 555, "wdth": 100}, inplace=True)
    if chars == WORDMARK:
        instantiateVariableFont(font, {"wght": 800}, inplace=True)
        # C only ever precedes the l of the wordmark.
        key = font.getBestCmap()[ord("C")]
        advance, side = font["hmtx"][key]
        font["hmtx"][key] = (advance + round(font["head"].unitsPerEm * .028), side)
    options = subset.Options()
    options.name_IDs = [0, 5, 8, 9, 11, 12, 14]
    options.name_languages = [0x409]
    options.layout_features = ["kern"]
    options.recalc_timestamp = False
    builder = subset.Subsetter(options=options)
    builder.populate(text=chars)
    builder.subset(font)
    missing = set(map(ord, chars)) - set(font.getBestCmap())
    if missing:
        raise ValueError("Missing " + "".join(map(chr, missing)))
    names = font["name"]
    license_text = notice.read_text(encoding="utf-8-sig")
    for number, text in {
        1: family, 2: "Regular", 3: family + " 1.0", 4: family,
        6: family.replace(" ", "") + "-Regular", 13: license_text
    }.items():
        names.setName(text, number, 3, 1, 0x409)
    # Each private family has one cut. Keep its drawn weight and avoid
    # synthesizing an additional bold face on either platform.
    font["OS/2"].usWeightClass = 400
    font["OS/2"].fsSelection = (font["OS/2"].fsSelection & ~33) | 64
    font["head"].macStyle &= ~3
    font.save(output)
    print(output.name, len(font.getBestCmap()), output.stat().st_size, sha256(output.read_bytes()).hexdigest())


if __name__ == "__main__":
    inputs = Path(sys.argv[1])
    out = Path(__file__).resolve().parents[1] / "assets" / "fonts"
    labels = "".join((out / "labels.txt").read_text(encoding="utf8").split())
    make(inputs, out / "latin.ttf", "OneClash Pebble", "".join(map(chr, range(32,127))),
         "Fredoka.ttf", "2ba02e68b152868aef9ba28e24b3648c7d457fe6f25c761f2c2c53fb61a73fc8",
         out / "OFL-Fredoka.txt")
    make(inputs, out / "controls.ttf", "OneClash Soft", labels,
         "ResourceHanRoundedCN-Medium.ttf", "b2ec1727fbc04b70255db6cb71be0eca3b7a7167ef11655059c5576cc920143f",
         out / "OFL-Rounded.txt")
    make(inputs, out / "title.ttf", "OneClash Round", TITLES + labels,
         "ResourceHanRoundedCN-Bold.ttf", "f713907a21a10701cd68a7ce3e345ccdce46c789e1809d65ace54e095d7107c3",
         out / "OFL-Rounded.txt")
    make(inputs, out / "brand.ttf", "OneClash Label", WORDMARK,
         "Nunito.ttf", "bb55a5ca5c2042335b3991af27c4d0705d0ef41cac6164ac737fd8f2a1e85207",
         out / "OFL-Nunito.txt")
