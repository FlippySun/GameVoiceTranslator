"""生成三套控制台页面的风格样稿（a.html / b.html / c.html）。仅用于挑选风格，数据是假的。"""
from pathlib import Path

HERE = Path(__file__).parent

LOGO = """<svg class="logo" viewBox="0 0 100 100">
<g fill="#22c6e0" stroke="#22c6e0"><path d="M22.1 69.5A34 34 0 0 1 71.9 24" fill="none" stroke-width="9" stroke-linecap="round"/><path d="M77 17.9L78.2 29.4L66.8 30.1Z" stroke-width="3" stroke-linejoin="round"/></g>
<g fill="#ff9436" stroke="#ff9436" transform="rotate(180 50 50)"><path d="M22.1 69.5A34 34 0 0 1 71.9 24" fill="none" stroke-width="9" stroke-linecap="round"/><path d="M77 17.9L78.2 29.4L66.8 30.1Z" stroke-width="3" stroke-linejoin="round"/></g>
<g fill="var(--logo-bar,#fff)"><rect x="37.5" y="42" width="6" height="16" rx="3"/><rect x="47" y="34" width="6" height="32" rx="3"/><rect x="56.5" y="42" width="6" height="16" rx="3"/></g></svg>"""


def wave(cls, heights):
    bars = "".join(f'<i style="height:{h}px;animation-delay:{(i % 9) * -0.11:.2f}s"></i>' for i, h in enumerate(heights))
    return f'<div class="wave {cls}">{bars}</div>'


H1 = [6, 9, 14, 22, 30, 24, 17, 28, 36, 25, 15, 20, 33, 27, 18, 12, 24, 31, 21, 14, 10, 17, 25, 19, 12, 8, 6, 9, 13, 8, 6, 5]
H2 = [5, 6, 8, 11, 9, 7, 6, 10, 15, 12, 8, 6, 5, 7, 9, 13, 18, 14, 9, 7, 6, 5, 8, 10, 7, 6, 5, 6, 8, 6, 5, 5]

NAV = [("控制台", "M3 11l9-7 9 7v9h-6v-6H9v6H3z"), ("设备与接入", "M4 5h16v10H4zM9 20h6M12 15v5"),
       ("声音", "M4 9h4l5-4v14l-5-4H4zM16 9a5 5 0 010 6"), ("术语", "M5 4h13v16H5zM9 8h6M9 12h6"),
       ("语音包", "M9 18V5l11-2v13M9 18a3 2 0 11-6 0 3 2 0 016 0zM20 16a3 2 0 11-6 0 3 2 0 016 0z"),
       ("浮窗与快捷键", "M3 6h18v12H3zM7 10h1M11 10h1M15 10h1M8 14h8"), ("数据", "M4 20V10M10 20V4M16 20v-7M21 20H3"),
       ("设置", "M12 9a3 3 0 100 6 3 3 0 000-6zM12 3v3M12 18v3M3 12h3M18 12h3M5.6 5.6l2.1 2.1M16.3 16.3l2.1 2.1M18.4 5.6l-2.1 2.1M7.7 16.3l-2.1 2.1")]

nav = "".join(f'<a class="{"on" if i == 0 else ""}"><svg viewBox="0 0 24 24"><path d="{d}"/></svg><span>{t}</span></a>'
              for i, (t, d) in enumerate(NAV))


def channel(kind, title, voice, l1, v1, l2, v2, heights, vol, hint, switch):
    return f"""<section class="card ch {kind}">
<header><b>{title}</b><em>音色 {voice}</em><span class="live">{"正在听" if kind == "me" else "等待中"}</span></header>
<div class="langs"><label>{l1}<u>{v1}</u></label><s>→</s><label>{l2}<u>{v2}</u></label></div>
{wave(kind, heights)}
<div class="vol"><span>音量</span><div class="track"><div style="width:{vol}%"></div></div><span>{vol * 2}%</span></div>
<footer><span class="sw"></span>{switch}<kbd>{hint}</kbd></footer></section>"""


BODY = f"""<div class="bg"></div><div class="app">
<aside><div class="brand">{LOGO}<strong>游戏双译</strong></div><nav>{nav}</nav>
<div class="cost"><span>今天</span><b>¥0.42</b><small>单次上限 ¥5</small><div class="track"><div style="width:8%"></div></div></div></aside>
<main>
<div class="top"><div class="search">搜索功能、切换音色…<kbd>Ctrl K</kbd></div>
<div class="tool">☾</div><div class="win">—　▢　✕</div></div>
<section class="card hero"><button class="power"><svg viewBox="0 0 24 24"><path d="M12 3v8M6.5 6.5a8 8 0 1011 0"/></svg></button>
<div><h1>正在翻译</h1><p>术语：使命召唤（DMZ / 多人） · 运行 00:42:18</p></div>
<div class="kpi"><div><small>本局句数</small><b>128</b></div><div><small>平均延迟</small><b>1.4<i>秒</i></b></div></div></section>
<div class="two">
{channel("me", "我 → 队友", "个人音色", "我说", "中文", "队友听", "English", H1, 50, "F8", "发送译音给队友")}
{channel("mate", "队友 → 我", "龙安洋", "队友说", "English", "我听", "中文", H2, 50, "F11", "翻译播报")}
</div>
<section class="card talk"><header><b>对话</b><span>历史记录　清空</span></header>
<div class="msg mate"><small>队友 B · EN → 中 · 在找你</small><p>我倒在楼梯那儿了，能拉我一下吗？</p><em>I'm down by the stairs, can you res me?</em></div>
<div class="msg me"><small>我 · 中 → EN · 已发送</small><p>等我两秒，我马上到</p><em>Give me two seconds, I'm coming.</em></div>
<div class="msg mate"><small>Ryan · EN → 中</small><p>撤离点在哪？</p><em>Where is the exfil?</em></div></section>
</main></div>"""

BASE = """
*{box-sizing:border-box;margin:0;padding:0}
body{width:1180px;height:800px;overflow:hidden;font-family:"Segoe UI Variable Text","Microsoft YaHei UI",sans-serif;background:var(--bg);color:var(--text);font-size:13px}
.bg{position:fixed;inset:0;pointer-events:none}
.app{position:relative;display:grid;grid-template-columns:var(--side) 1fr;height:800px}
aside{display:flex;flex-direction:column;padding:18px 14px;gap:18px}
.brand{display:flex;align-items:center;gap:10px;font-size:15px}.logo{width:34px;height:34px}
nav{display:flex;flex-direction:column;gap:3px}
nav a{display:flex;align-items:center;gap:11px;padding:9px 11px;border-radius:var(--r2);color:var(--dim)}
nav svg,.power svg{width:17px;height:17px;fill:none;stroke:currentColor;stroke-width:1.6;stroke-linecap:round;stroke-linejoin:round}
.cost{margin-top:auto;display:grid;grid-template-columns:1fr auto;gap:4px;padding:13px;border-radius:var(--r2);background:var(--card);border:1px solid var(--line);color:var(--dim)}
.cost b{color:var(--text)}.cost small{grid-column:1/3}.cost .track{grid-column:1/3}
main{display:flex;flex-direction:column;gap:var(--gap);padding:0 22px 20px;min-width:0}
.top{display:flex;align-items:center;gap:12px;height:50px;flex:none}
.search{width:280px;display:flex;justify-content:space-between;align-items:center;padding:6px 8px 6px 13px;border:1px solid var(--line);border-radius:var(--r2);color:var(--dim);background:var(--card)}
kbd{font:11px "Cascadia Mono",Consolas,monospace;border:1px solid var(--line);border-radius:5px;padding:1px 6px;color:var(--dim)}
.tool{width:30px;height:30px;display:grid;place-items:center;border:1px solid var(--line);border-radius:var(--r2)}
.win{margin-left:auto;color:var(--dim)}
.card{position:relative;background:var(--card);border:1px solid var(--line);border-radius:var(--r);padding:16px 18px}
.hero{display:flex;align-items:center;gap:18px}
h1{font-family:"Segoe UI Variable Display","Microsoft YaHei UI";font-size:var(--h1);font-weight:600}
.hero p{color:var(--dim);margin-top:2px}
.power{width:58px;height:58px;border-radius:50%;border:0;display:grid;place-items:center;background:var(--power);color:var(--power-ink);box-shadow:var(--power-glow)}
.power svg{width:24px;height:24px;stroke-width:2}
.kpi{margin-left:auto;display:flex;gap:30px;text-align:right}.kpi small{display:block;color:var(--dim)}
.kpi b{font-size:24px;font-weight:600;font-variant-numeric:tabular-nums}.kpi i{font-size:12px;font-style:normal;color:var(--dim);margin-left:3px}
.two{display:grid;grid-template-columns:1fr 1fr;gap:var(--gap)}
.ch{--c:#22c6e0}.ch.mate{--c:#ff9436}
.ch header,.talk header{display:flex;align-items:center;gap:9px}
.ch header b{color:var(--c);font-size:14px}.ch em{font-style:normal;color:var(--dim)}
.live{margin-left:auto;color:var(--c);display:flex;align-items:center;gap:6px}.live:before{content:"";width:7px;height:7px;border-radius:50%;background:var(--c);box-shadow:0 0 9px var(--c)}
.mate .live{color:var(--dim)}.mate .live:before{background:var(--dim);box-shadow:none}
.langs{display:flex;align-items:center;gap:10px;margin-top:12px;color:var(--dim)}.langs s{text-decoration:none}
.langs label{flex:1;display:flex;align-items:center;gap:8px}
.langs u{flex:1;text-decoration:none;color:var(--text);padding:5px 10px;border:1px solid var(--line);border-radius:var(--r2);background:var(--well)}
.wave{display:flex;align-items:center;justify-content:space-between;height:44px;margin:8px 0}
.wave i{width:4px;border-radius:2px;background:var(--c);animation:pulse .9s ease-in-out infinite alternate}
.wave.mate i{opacity:.4;animation-duration:2.4s}
@keyframes pulse{from{transform:scaleY(.45)}to{transform:scaleY(1)}}
.vol{display:flex;align-items:center;gap:10px;color:var(--dim)}
.track{flex:1;height:4px;border-radius:2px;background:var(--well);overflow:hidden}.track div{height:100%;background:var(--c,#22c6e0)}
.ch footer{display:flex;align-items:center;gap:10px;margin-top:12px;padding-top:12px;border-top:1px solid var(--line)}.ch footer kbd{margin-left:auto}
.sw{width:34px;height:19px;border-radius:10px;background:var(--c);position:relative}.sw:after{content:"";position:absolute;right:2px;top:2px;width:15px;height:15px;border-radius:50%;background:#fff}
.talk{flex:1;min-height:0;display:flex;flex-direction:column;gap:9px;overflow:hidden}
.talk header span{margin-left:auto;color:var(--dim)}
.msg{max-width:62%;padding:8px 13px;border-radius:var(--r2);background:var(--well);border:1px solid var(--line)}
.msg.me{align-self:flex-end}.msg small{color:#ff9436}.msg.me small{color:#22c6e0}
.msg p{font-size:14px;margin:1px 0}.msg em{font-style:normal;color:var(--dim);font-size:12px}
@property --a{syntax:"<angle>";inherits:false;initial-value:120deg}
"""

STYLES = {
    # A 深空流光：光晕、点阵、走动的流光边框
    "a": """
:root{--bg:#06070b;--card:rgba(18,20,30,.78);--well:rgba(255,255,255,.04);--line:rgba(255,255,255,.09);--text:#f1f3fa;--dim:#8b91a7;--side:208px;--r:16px;--r2:10px;--gap:13px;--h1:24px;
--power:conic-gradient(from 200deg,#22c6e0,#7a7bff,#ff9436,#22c6e0);--power-ink:#fff;--power-glow:0 0 34px rgba(34,198,224,.55),0 0 0 6px rgba(34,198,224,.09)}
.bg{background:radial-gradient(520px 320px at 30% -5%,rgba(34,198,224,.22),transparent 70%),radial-gradient(560px 360px at 100% 30%,rgba(255,148,54,.15),transparent 70%),radial-gradient(600px 400px at 40% 110%,rgba(122,123,255,.16),transparent 70%)}
.bg:after{content:"";position:absolute;inset:0;background:radial-gradient(rgba(255,255,255,.09) 1px,transparent 1px) 0 0/22px 22px;mask-image:linear-gradient(180deg,#000,transparent 55%)}
aside{border-right:1px solid var(--line);background:rgba(8,9,14,.6)}
nav a.on{color:#fff;background:linear-gradient(90deg,rgba(34,198,224,.2),transparent);box-shadow:inset 2px 0 #22c6e0}
.hero:before,.ch.me:before{content:"";position:absolute;inset:-1px;border-radius:inherit;padding:1.5px;background:conic-gradient(from var(--a),transparent 0 70%,#22c6e0,#ff9436,transparent 95%);-webkit-mask:linear-gradient(#000 0 0) content-box,linear-gradient(#000 0 0);-webkit-mask-composite:xor;mask-composite:exclude;animation:beam 4s linear infinite}
@keyframes beam{to{--a:480deg}}
h1{background:linear-gradient(90deg,#fff,#8be7f5);-webkit-background-clip:text;color:transparent}
.wave i{box-shadow:0 0 8px var(--c)}
""",
    # B 极简精密：纯黑、细线、无圆润装饰、等宽数字
    "b": """
:root{--bg:#000;--card:#000;--well:#0d0d0e;--line:#232326;--text:#ededed;--dim:#77777f;--side:196px;--r:8px;--r2:6px;--gap:0px;--h1:22px;
--power:#ededed;--power-ink:#000;--power-glow:none}
aside{border-right:1px solid var(--line)}.logo{width:26px;height:26px}
nav a{padding:7px 10px}nav a.on{color:#fff;background:#161618}
main{padding:0}.top{padding:0 20px;border-bottom:1px solid var(--line)}
.card{border-width:0 0 1px;border-radius:0;padding:16px 22px}.cost{border-width:1px;border-radius:6px;padding:12px}
.two .ch:first-child{border-right:1px solid var(--line)}
.power{width:46px;height:46px}.kpi b{font-family:"Cascadia Mono",Consolas,monospace;font-weight:400}
.wave i{width:2px;border-radius:0}.live:before{box-shadow:none}
.talk{gap:0;border:0}.talk header{padding-bottom:8px}
.msg{max-width:100%;align-self:stretch!important;border-width:1px 0 0;border-radius:0;background:none;display:grid;grid-template-columns:170px 1fr;padding:11px 0;column-gap:12px}
.msg small{grid-row:span 2}
""",
    # C 通透玻璃：大圆角、毛玻璃、大字号、顶部胶囊导航
    "c": """
:root{--bg:#10131f;--card:rgba(255,255,255,.075);--well:rgba(255,255,255,.08);--line:rgba(255,255,255,.14);--text:#fff;--dim:rgba(255,255,255,.62);--side:88px;--r:26px;--r2:14px;--gap:14px;--h1:31px;
--power:#fff;--power-ink:#10131f;--power-glow:0 10px 34px rgba(0,0,0,.35)}
.bg{background:radial-gradient(480px 480px at 12% 18%,#1b6f95,transparent 70%),radial-gradient(520px 520px at 92% 12%,#a4551f,transparent 70%),radial-gradient(620px 520px at 62% 105%,#46308f,transparent 72%)}
.card,aside,.search,.tool{backdrop-filter:blur(40px) saturate(150%)}
aside{margin:14px 0 14px 14px;padding:16px 8px;border-radius:30px;background:var(--card);border:1px solid var(--line);align-items:center}
.brand strong{display:none}.logo{width:42px;height:42px}
nav{gap:5px;align-items:center}nav a{flex-direction:column;gap:3px;width:64px;padding:8px 2px;font-size:10px;text-align:center}nav span{white-space:nowrap}nav a:nth-child(6) span{font-size:9px}
nav a.on{background:#fff;color:#10131f}
.cost{display:block;text-align:center;padding:8px 4px;width:64px}.cost span,.cost small,.cost .track{display:none}
.card{box-shadow:inset 0 1px rgba(255,255,255,.12),0 16px 40px rgba(0,0,0,.18)}
.hero{padding:20px 24px}.power{width:66px;height:66px}.kpi b{font-size:30px}
.search,.tool{border-radius:30px}
.wave i{width:6px;border-radius:3px}
.msg{border:0;border-radius:20px;background:rgba(255,255,255,.11)}.msg.me{background:rgba(34,198,224,.24)}
""",
}

for key, css in STYLES.items():
    html = f'<!doctype html><html lang="zh"><head><meta charset="utf-8"><title>样稿 {key.upper()}</title><style>{BASE}{css}</style></head><body>{BODY}</body></html>'
    (HERE / f"{key}.html").write_text(html, encoding="utf-8")
print("ok")
