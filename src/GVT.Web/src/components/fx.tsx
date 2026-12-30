// 动效：声音波形、背景光晕；logo 在 logo.tsx，共用的时钟和音量在 motion.ts。
// 背景光、边框流光参考 Magic UI（MIT）的做法用纯 CSS 渐变实现。
import { useEffect, useRef } from "react";
import { listen } from "../bridge.ts";
import { audio, useFrame } from "./motion.ts";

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

/**
 * 三团光晕：青色跟我的麦克风，橙色跟队友的声音，紫色两边都跟。
 * 闲着时各走各的路线、缩放、拉伸、忽虚忽实；有声音时变大变亮，音量突然变大时弹一下。
 */
const GLOWS = [
  { fx: 0.071, fy: 0.113, ax: 130, ay: 90, breathe: 5.3, phase: 0, jump: 46, hear: () => audio.mic },
  { fx: 0.089, fy: 0.067, ax: 120, ay: 100, breathe: 6.4, phase: 2.1, jump: 46, hear: () => audio.mate },
  { fx: 0.047, fy: 0.097, ax: 260, ay: 70, breathe: 7.7, phase: 4.2, jump: -64, hear: () => (audio.mic.value > audio.mate.value ? audio.mic : audio.mate) },
];

export function Backdrop() {
  const root = useRef<HTMLDivElement>(null);
  // 弹跳用的弹簧：位置和速度
  const springs = useRef(GLOWS.map(() => ({ x: 0, v: 0, hit: 0 })));
  const odd = useRef(false);
  useFrame((t, dt) => {
    // 半透明面板要跟着背景重新模糊，背景半速画就够顺了
    odd.current = !odd.current;
    if (odd.current && dt) return;
    const step = dt * 2;
    const glows = root.current!.children;
    GLOWS.forEach((g, i) => {
      const el = glows[i] as HTMLElement;
      const [soft, core] = el.children as unknown as HTMLElement[];
      const ch = g.hear();
      const spring = springs.current[i];
      if (ch.hit - spring.hit > 0.12) spring.v += (ch.hit - spring.hit) * 16;
      spring.hit = ch.hit;
      spring.v += (-150 * spring.x - 9 * spring.v) * Math.min(step, 0.05);
      spring.x += spring.v * Math.min(step, 0.05);

      const wave = (f: number, p: number) => Math.sin(t * f * Math.PI * 2 + p);
      const breathe = wave(1 / g.breathe, g.phase);
      const stretch = 0.16 * wave(1 / (g.breathe * 1.7), g.phase + 1);
      const size = 1 + 0.16 * breathe + 0.5 * ch.value + 0.28 * spring.x;
      const x = g.ax * (wave(g.fx, g.phase) + 0.3 * wave(g.fx * 2.7, g.phase * 2));
      const y = g.ay * (wave(g.fy, g.phase + 1.3) + 0.3 * wave(g.fy * 2.3, g.phase)) + g.jump * spring.x;
      el.style.transform = `translate3d(${x.toFixed(1)}px,${y.toFixed(1)}px,0) rotate(${(wave(0.031, g.phase) * 35).toFixed(1)}deg) scale(${(size * (1 + stretch)).toFixed(3)},${(size * (1 - stretch)).toFixed(3)})`;
      el.style.setProperty("--lift", (1 + 0.18 * breathe + 1.1 * ch.value + 0.5 * Math.max(0, spring.x)).toFixed(3));
      // 虚实：中心那层越亮，看起来越聚、边界越清楚
      const focus = 0.5 + 0.5 * wave(1 / (g.breathe * 1.3), g.phase + 2);
      core.style.opacity = Math.min(1, 0.15 + 0.5 * focus + 0.6 * ch.value + 0.4 * ch.hit).toFixed(3);
      core.style.transform = `scale(${(0.55 + 0.2 * (1 - focus) + 0.25 * ch.value + 0.2 * spring.x).toFixed(3)})`;
      soft.style.opacity = (1 - 0.3 * focus).toFixed(3);
    });
  });
  return (
    <div ref={root} className="backdrop" aria-hidden>
      {GLOWS.map((_, i) => (
        <i key={i}>
          <b className="soft" />
          <b className="core" />
        </i>
      ))}
    </div>
  );
}
