// logo：两道弧一直在转（快慢起伏、长短呼吸），中间的竖条安静时是一对会眨会看的眼睛，有声音时变回跟着音量跳的声波。
import { animate } from "animejs";
import { useEffect, useRef, type MutableRefObject } from "react";
import { audio, pointer, reducedMotion, useFrame } from "./motion.ts";

/**
 * 四种形态（来自 design/logo 里的主图和三个变体），画在 0–100 的画布上，圆心 (50,50)。
 * r 弧的半径，from / to 起止角（度，顺时针），w 线宽。
 * 箭头都朝弧前进的方向：tip 箭尖超出弧末端多少度，out / inn 外侧和内侧倒钩离弧中线多远。
 * half = 1 是“半个箭头”：外缘顺着弧一直走到箭尖，只在内侧留倒钩。
 * 四种形态逐个数字插值，朝向一致，变形时不会突然冒出尖角。
 */
export const LOGO_SHAPES = {
  main: { r: 34, from: 145, to: 310, w: 8.5, tip: 14, out: 8, inn: 8, half: 0 },
  bold: { r: 33, from: 153, to: 309, w: 10.5, tip: 14, out: 8.8, inn: 8.8, half: 0 },
  thin: { r: 34.5, from: 138, to: 308, w: 5.5, tip: 13, out: 6.5, inn: 6.5, half: 0 },
  bubble: { r: 33.5, from: 154, to: 308, w: 10.5, tip: 17, out: 6, inn: 11, half: 1 },
};
export type LogoShape = keyof typeof LOGO_SHAPES;
type Shape = (typeof LOGO_SHAPES)[LogoShape];

export type Rig = Shape & {
  angle: number; // 整个圆环转到的角度
  boost: number; // 额外的转速（度/秒），冲一下再慢下来
  draw: number; // 弧画出了多少（启动动画用）
  eyes: number; // 0 = 三根声波条，1 = 两只眼睛
  open: number; // 眼睛睁开多少
  wide: number; // 眼睛高矮（瞪大 / 眯起）
  gx: number; // 看向哪里
  gy: number;
  scripted: boolean; // 启动动画接管时，不自己转、不自己眨眼
  fake: number; // 启动动画里假装有声音
  shape: LogoShape;
};

const newRig = (): Rig => ({ ...LOGO_SHAPES.main, angle: 0, boost: 0, draw: 1, eyes: 1, open: 1, wide: 1, gx: 0, gy: 0, scripted: false, fake: 0, shape: "main" });

export function morph(rig: Rig, shape: LogoShape, duration = 520, ease = "inOutCubic") {
  if (rig.shape === shape) return;
  rig.shape = shape;
  animate(rig, { ...LOGO_SHAPES[shape], duration, ease });
}

const polar = (angle: number, r: number) => {
  const a = (angle * Math.PI) / 180;
  return `${(50 + r * Math.cos(a)).toFixed(2)} ${(50 + r * Math.sin(a)).toFixed(2)}`;
};

/** 弧和箭头的路径。箭头的三个点：外侧倒钩、箭尖、内侧倒钩。 */
function outline(s: Shape, r: number, width: number, sweep: number) {
  // 描边还会向外扩 1.25，半个箭头的外缘要刚好和弧的外缘对齐
  const edge = width / 2 - 1.25;
  const out = mix(s.out, edge, s.half);
  const tip = mix(0, edge - 0.6, s.half);
  return {
    arc: `M${polar(s.to - sweep, r)} A${r.toFixed(2)} ${r.toFixed(2)} 0 0 1 ${polar(s.to, r)}`,
    head: `M${polar(s.to, r + out)} L${polar(s.to + s.tip, r + tip)} L${polar(s.to, r - s.inn)} Z`,
  };
}

const BAR = [
  { x: 41.5, h: 16 },
  { x: 50, h: 32 },
  { x: 58.5, h: 16 },
];
const EYE_X = [40.6, 50, 59.4];

const mix = (a: number, b: number, k: number) => a + (b - a) * k;
const toward = (from: number, to: number, rate: number, dt: number) => from + (to - from) * (1 - Math.exp(-rate * dt));
const random = (a: number, b: number) => a + Math.random() * (b - a);

export type LogoState = "idle" | "running" | "listening" | "playing" | "intro";

export function Logo({
  size = 40,
  state = "idle",
  showoff,
  rigRef,
}: {
  size?: number;
  state?: string;
  /** 闲着时隔一阵把几种形态轮一遍（控制台中间那个大的） */
  showoff?: boolean;
  rigRef?: MutableRefObject<Rig | null>;
}) {
  const svg = useRef<SVGSVGElement>(null);
  const rig = useRef<Rig>(null as unknown as Rig);
  rig.current ??= newRig();
  if (rigRef) rigRef.current = rig.current;
  const parts = useRef<{ ring: SVGGElement; arcs: SVGPathElement[]; heads: SVGPathElement[]; face: SVGGElement; bars: SVGRectElement[] } | null>(null);
  // 眨眼、张望、变身各自的下一次时间
  const next = useRef({ blink: 1.2, blinks: 0, look: 0.6, mood: 7, show: 5, whoosh: 6, tx: 0, ty: 0, wink: -1, wave: 0 });
  const busy = useRef(state);
  busy.current = state;

  useEffect(() => {
    const el = svg.current!;
    parts.current = {
      ring: el.querySelector(".arcs")!,
      arcs: [...el.querySelectorAll<SVGPathElement>(".arc")],
      heads: [...el.querySelectorAll<SVGPathElement>(".head")],
      face: el.querySelector(".bars")!,
      bars: [...el.querySelectorAll<SVGRectElement>(".bars rect")],
    };
    if (reducedMotion()) {
      rig.current.eyes = 0;
      draw(0);
    }
  }, []);

  function step(t: number, dt: number, awake: boolean) {
    const s = rig.current;
    const n = next.current;
    const mic = audio.mic.value;
    const mate = audio.mate.value;
    const level = Math.max(mic, mate, s.fake);
    const state = busy.current;

    if (!s.scripted) {
      // 转速一直起伏，偶尔猛地甩一圈
      const base = state === "listening" || state === "playing" ? 120 : state === "running" ? 48 : 30;
      const sway = 1 + 0.85 * Math.sin((t * Math.PI * 2) / 4.6) + 0.35 * Math.sin((t * Math.PI * 2) / 1.9);
      if (awake && t > n.whoosh) {
        n.whoosh = t + random(5, 9);
        s.boost = 420;
      }
      s.boost *= Math.exp(-2.4 * dt);
      s.angle = (s.angle + (base * sway + s.boost + level * 320 + (audio.mic.hit + audio.mate.hit) * 260) * dt) % 360;

      // 形态：我在说话 = 粗弧，队友在说话 = 对话气泡，都安静 = 主图（大 logo 偶尔轮着变一遍）
      if (mate > 0.12) {
        morph(s, "bubble", 420);
        n.wave = t + 0.9;
      } else if (mic > 0.12) {
        morph(s, "bold", 420);
        n.wave = t + 0.9;
      } else if (showoff && awake && t > n.show) {
        const order: LogoShape[] = ["main", "thin", "bubble", "bold"];
        const to = order[(order.indexOf(s.shape) + 1) % order.length];
        morph(s, to, 900);
        s.boost = 300;
        n.show = t + (to === "main" ? random(7, 10) : 2.8);
      } else if (t > n.wave && !showoff && s.shape !== "main") morph(s, "main");

      // 有声音时眼睛变回声波条
      s.eyes = toward(s.eyes, t < n.wave ? 0 : 1, 14, dt);

      // 眨眼，三成概率连眨两下
      if (t > n.blink) {
        n.blinks = t;
        n.blink = t + (Math.random() < 0.3 ? 0.3 : random(1.8, 4.2));
      }
      const k = (t - n.blinks) / 0.2;
      s.open = k >= 0 && k < 1 ? 1 - Math.sin(Math.PI * k) * 0.9 : 1;

      // 张望；鼠标刚动过就看鼠标
      if (t > n.look) {
        n.look = t + random(0.7, 2.4);
        const center = Math.random() < 0.15;
        // 不看正前方时总是偏得明显一点
        n.tx = center ? 0 : (Math.random() < 0.5 ? -1 : 1) * random(3.5, 8);
        n.ty = center ? 0 : random(-6, 4.5);
      }
      let tx = n.tx;
      let ty = n.ty;
      if (performance.now() - pointer.at < 1600) {
        const box = svg.current!.getBoundingClientRect();
        const dx = pointer.x - (box.x + box.width / 2);
        const dy = pointer.y - (box.y + box.height / 2);
        const far = Math.hypot(dx, dy) || 1;
        const reach = Math.min(1, far / 160);
        tx = (dx / far) * 8 * reach;
        ty = (dy / far) * 6 * reach;
      }
      s.gx = toward(s.gx, tx, 16, dt);
      s.gy = toward(s.gy, ty, 16, dt);

      // 小表情：瞪大、笑眯眼、单眼眨
      if (t > n.mood) {
        n.mood = t + random(5, 10);
        const pick = Math.floor(random(0, 3));
        if (pick === 2) n.wink = t;
        else animate(s, { wide: [{ to: pick ? 1.35 : 0.42, duration: 180 }, { to: pick ? 1.35 : 0.42, duration: 520 }, { to: 1, duration: 320 }], ease: "outQuad" });
      }
    }
    draw(t);
  }

  function draw(t: number) {
    const p = parts.current;
    if (!p) return;
    const s = rig.current;
    const n = next.current;
    const level = Math.max(audio.mic.value, audio.mate.value, s.fake);
    const still = reducedMotion();
    const breathe = still ? 0 : Math.sin((t * Math.PI * 2) / 3.1);

    // 弧：长短、粗细、半径一起呼吸，音量大时再撑开一点
    const full = s.to - s.from;
    const sweep = Math.max(0.01, Math.min(168, full + (s.scripted || still ? 0 : breathe * 18 - 6) + level * 12) * s.draw);
    const r = s.r + breathe * 0.7 + level * 1.4;
    const width = s.w * (1 + breathe * 0.06 + level * 0.1);
    const { arc, head } = outline(s, r, width, sweep);
    for (const path of p.arcs) {
      path.setAttribute("d", arc);
      path.setAttribute("stroke-width", width.toFixed(2));
    }
    for (const path of p.heads) {
      path.setAttribute("d", head);
      path.style.opacity = String(Math.min(1, Math.max(0, s.draw * 4 - 3)));
    }
    p.ring.setAttribute("transform", `rotate(${s.angle.toFixed(2)} 50 50) translate(50 50) scale(${(1 + breathe * 0.018 + level * 0.04).toFixed(4)}) translate(-50 -50)`);

    // 中间：声波条和眼睛之间过渡
    const e = s.eyes;
    const bob = still || s.scripted ? 0 : Math.sin(t * 2.3) * 0.7;
    const winking = (t - n.wink) / 0.34;
    for (let i = 0; i < 3; i++) {
      const bar = BAR[i];
      const wave = still ? 0 : Math.sin(t * 15 + i * 2.2);
      const barH = Math.min(44, bar.h * (1 + level * 0.95 + wave * level * 0.45));
      const side = i - 1; // -1 左眼，1 右眼
      // 往一边看时，那一侧的眼睛稍窄、稍矮，像在球面上转过去
      const turn = 1 - Math.max(0, side * s.gx) * 0.03;
      const eyeW = i === 1 ? 0 : 10.4 * turn;
      let eyeH = i === 1 ? 0 : 17 * turn * s.open * s.wide;
      if (i === 2 && winking >= 0 && winking < 1) eyeH *= 1 - Math.sin(Math.PI * winking) * 0.92;
      const w = Math.max(0, mix(5, eyeW, e));
      const h = Math.max(i === 1 && e > 0.96 ? 0 : 2.2, mix(barH, eyeH, e));
      const x = mix(bar.x, EYE_X[i] + s.gx, e);
      const y = 50 + (s.gy + bob) * e;
      const rect = p.bars[i];
      rect.setAttribute("x", (x - w / 2).toFixed(2));
      rect.setAttribute("y", (y - h / 2).toFixed(2));
      rect.setAttribute("width", w.toFixed(2));
      rect.setAttribute("height", h.toFixed(2));
      rect.setAttribute("rx", (Math.min(w, h) / 2).toFixed(2));
    }
    // 看向一边时整张脸跟着歪一点
    p.face.setAttribute("transform", `rotate(${(s.gx * 1.3 * e).toFixed(2)} ${(50 + s.gx * e).toFixed(2)} ${(50 + s.gy * e).toFixed(2)})`);
  }

  useFrame(step);

  const s = LOGO_SHAPES.main;
  const first = outline(s, s.r, s.w, s.to - s.from);
  const turn = (side: string) => (side === "mate" ? "rotate(180 50 50)" : undefined);
  return (
    <svg ref={svg} className={`logo ${state}`} width={size} height={size} viewBox="0 0 100 100" aria-hidden>
      {/* 先画两道弧，再画两个箭头：箭头永远在最上面，不会被另一道弧的尾巴盖住 */}
      <g className="arcs">
        {["me", "mate"].map((side) => (
          <g key={side} className={side} transform={turn(side)}>
            <path className="arc" d={first.arc} fill="none" strokeWidth={s.w} strokeLinecap="round" />
          </g>
        ))}
        {["me", "mate"].map((side) => (
          <g key={`${side}-head`} className={side} transform={turn(side)}>
            <path className="head" d={first.head} strokeWidth="2.5" strokeLinejoin="round" />
          </g>
        ))}
      </g>
      <g className="bars">
        {BAR.map((b) => (
          <rect key={b.x} x={b.x - 2.5} y={50 - b.h / 2} width="5" height={b.h} rx="2.5" />
        ))}
      </g>
    </svg>
  );
}
