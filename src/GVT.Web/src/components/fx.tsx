// 动效：logo 变形、控制台圆环、声音波形、背景光。
// 背景光、边框流光参考 Magic UI（MIT）的做法用纯 CSS 实现；logo 四种形态之间用 anime.js 做路径变形。
import { animate } from "animejs";
import { useEffect, useRef } from "react";
import { listen } from "../bridge.ts";

/**
 * logo 的四种形态（design/logo 里的主图和三个变体），都画在 0–100 的画布上、用同样的指令序列，可以互相变形。
 * arc = 左上那道弧，head = 箭头；右下那一半是旋转 180°。
 */
export const LOGO_SHAPES = {
  main: { arc: "M22.1 69.5 A34 34 0 0 1 71.9 24", head: "M77 17.9 L78.2 29.4 L66.8 30.1 Z", width: 9 },
  bold: { arc: "M18.5 66 A35.5 35.5 0 0 1 72.8 23.5", head: "M82 14 L82 36 L60 36 Z", width: 13 },
  thin: { arc: "M20.5 71 A36 36 0 0 1 73.2 22.5", head: "M80 16 L81 31 L65 29 Z", width: 4.5 },
  bubble: { arc: "M27 77 A35 35 0 0 1 69 20.5", head: "M73 16 L78 33 L62 28 Z", width: 12 },
} as const;
export type LogoShape = keyof typeof LOGO_SHAPES;

export const BARS = [
  { x: 39, y: 42, h: 16 },
  { x: 47.5, y: 34, h: 32 },
  { x: 56, y: 42, h: 16 },
];

/** 静态 / 可动画的 logo。state：idle / listening / translating / playing 决定弧线和声波条怎么动。 */
export function Logo({ size = 40, state = "idle", svgRef, bars = true }: { size?: number; state?: string; svgRef?: any; bars?: boolean }) {
  const s = LOGO_SHAPES.main;
  return (
    <svg ref={svgRef} className={`logo ${state}`} width={size} height={size} viewBox="0 0 100 100" aria-hidden>
      <g className="arcs">
        {["me", "mate"].map((side) => (
          <g key={side} className={side} transform={side === "mate" ? "rotate(180 50 50)" : undefined}>
            <path className="arc" d={s.arc} fill="none" strokeWidth={s.width} strokeLinecap="round" />
            <path className="head" d={s.head} strokeWidth="2.5" strokeLinejoin="round" />
          </g>
        ))}
      </g>
      {bars && (
        <g className="bars">
          {BARS.map((b) => (
            <rect key={b.x} x={b.x} y={b.y} width="5" height={b.h} rx="2.5" />
          ))}
        </g>
      )}
    </svg>
  );
}

/** 把一个 Logo 变形到另一种形态。 */
export function morphLogo(svg: SVGSVGElement, shape: LogoShape, duration: number) {
  const s = LOGO_SHAPES[shape];
  animate(svg.querySelectorAll(".arc"), { d: s.arc, strokeWidth: s.width, duration, ease: "inOutExpo" });
  animate(svg.querySelectorAll(".head"), { d: s.head, duration, ease: "inOutExpo" });
}

/**
 * 实时声音波形：程序每 50 毫秒发一次两个通道的音量（dB），条子从右往左走。
 * 安静或没在运行时只留一排小点；窗口不在前台时程序端照样发，这里照样画（开销很小）。
 */
export function Wave({ channel, mirrored }: { channel: "mic" | "source"; mirrored?: boolean }) {
  const ref = useRef<HTMLCanvasElement>(null);
  useEffect(() => {
    const canvas = ref.current!;
    const levels: number[] = new Array(48).fill(0);
    let current = 0;
    const draw = () => {
      const dpr = window.devicePixelRatio || 1;
      const w = canvas.clientWidth;
      const h = canvas.clientHeight;
      if (!w || !h) return;
      if (canvas.width !== Math.round(w * dpr)) canvas.width = Math.round(w * dpr);
      if (canvas.height !== Math.round(h * dpr)) canvas.height = Math.round(h * dpr);
      const g = canvas.getContext("2d")!;
      g.setTransform(dpr, 0, 0, dpr, 0, 0);
      g.clearRect(0, 0, w, h);
      g.fillStyle = getComputedStyle(canvas).color;
      const count = Math.min(levels.length, Math.floor(w / 8));
      for (let i = 0; i < count; i++) {
        const v = levels[levels.length - count + i];
        const bar = Math.max(4, v * h);
        const x = mirrored ? w - (i * 8 + 4) : w - ((count - 1 - i) * 8 + 4);
        g.globalAlpha = 0.3 + 0.7 * Math.min(1, v * 1.6);
        g.beginPath();
        g.roundRect(mirrored ? x : i * 8 + (w - count * 8), (h - bar) / 2, 4, bar, 2);
        g.fill();
      }
    };
    const off = listen("levels", (d) => {
      const target = Math.max(0, Math.min(1, (d[channel] + 60) / 60));
      current = target > current ? target : current * 0.82;
      levels.push(current < 0.02 ? 0 : current);
      levels.shift();
      draw();
    });
    const observer = new ResizeObserver(draw);
    observer.observe(canvas);
    // 主题换了颜色也要重画
    const theme = new MutationObserver(draw);
    theme.observe(document.documentElement, { attributes: true });
    draw();
    return () => {
      off();
      observer.disconnect();
      theme.disconnect();
    };
  }, [channel, mirrored]);
  return <canvas ref={ref} className="wave" />;
}

/** 当前通道状态决定 logo 怎么动。 */
export function logoState(home: any): string {
  if (!home?.Running) return "idle";
  const speaking = (s: string) => s === "Busy" || s === "Warn";
  if (speaking(home.SendDot)) return "listening";
  if (speaking(home.RecvDot)) return "playing";
  return "running";
}

export function Backdrop() {
  return (
    <div className="backdrop" aria-hidden>
      <i />
      <i />
      <i />
    </div>
  );
}
