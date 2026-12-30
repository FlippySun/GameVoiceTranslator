// 装饰动效共用的一个时钟和一份音量：logo、背景光晕、控制台圆环都跟着它动。
import { useEffect, useRef } from "react";
import { listen } from "../bridge.ts";

/** 一个方向的音量。value 0..1（起得快、落得慢），hit 在音量突然变大时冲一下再衰减。 */
export type Channel = { value: number; hit: number; target: number; floor: number; at: number };

const channel = (): Channel => ({ value: 0, hit: 0, target: 0, floor: -60, at: 0 });
export const audio = { mic: channel(), mate: channel() };

function push(ch: Channel, db: number, now: number) {
  // 底噪跟着最安静的时候走（往上很慢），比底噪高出一截才算有声音：麦克风的环境噪声不会让画面一直抖
  ch.floor = Math.max(-70, Math.min(-35, db < ch.floor ? db : ch.floor + 0.03));
  const next = Math.max(0, Math.min(1, (db - ch.floor - 8) / 28));
  if (next - ch.target > 0.16) ch.hit = Math.min(1, ch.hit + (next - ch.target) * 1.5);
  ch.target = next;
  ch.at = now;
}

function ease(ch: Channel, now: number, dt: number) {
  // 音量不变时程序不重复发；太久没有新数就当安静了
  if (now - ch.at > 450) ch.target = 0;
  const rate = ch.target > ch.value ? 28 : 7;
  ch.value += (ch.target - ch.value) * (1 - Math.exp(-rate * dt));
  if (ch.value < 0.004) ch.value = 0;
  ch.hit *= Math.exp(-5.5 * dt);
  if (ch.hit < 0.004) ch.hit = 0;
}

listen("levels", (d) => {
  const now = performance.now();
  push(audio.mic, d.mic, now);
  push(audio.mate, d.source, now);
});

export const pointer = { x: 0, y: 0, at: -1e9 };
window.addEventListener("pointermove", (e) => {
  pointer.x = e.clientX;
  pointer.y = e.clientY;
  pointer.at = performance.now();
});

export const reducedMotion = () => window.matchMedia("(prefers-reduced-motion: reduce)").matches;

/** t 秒，dt 距上一帧的秒数，awake = 窗口在前台。 */
export type Frame = (t: number, dt: number, awake: boolean) => void;
const frames = new Set<Frame>();
let last = 0;
let count = 0;

function loop(now: number) {
  // 启动动画期间不管窗口在不在前台都照常画，否则打开软件时点了别处，logo 就定住了
  const awake = !document.documentElement.classList.contains("asleep") || !!document.querySelector(".splash");
  const quiet = !audio.mic.value && !audio.mate.value && !audio.mic.hit && !audio.mate.hit && !audio.mic.target && !audio.mate.target;
  // 窗口在后台（在打游戏）：没声音就完全不画，隔一会儿看一眼；有声音也只画三分之一的帧数
  if (!awake && quiet) {
    setTimeout(() => requestAnimationFrame(loop), 100);
    return;
  }
  requestAnimationFrame(loop);
  if (!awake && ++count % 3) return;
  const dt = Math.min(0.05, (now - last) / 1000);
  last = now;
  ease(audio.mic, now, dt);
  ease(audio.mate, now, dt);
  frames.forEach((f) => f(now / 1000, dt, awake));
}
requestAnimationFrame(loop);

/** 每帧调用一次。系统关了动画效果时只调用一次，画出静止的样子。 */
export function useFrame(frame: Frame) {
  const latest = useRef(frame);
  latest.current = frame;
  useEffect(() => {
    const own: Frame = (t, dt, awake) => latest.current(t, dt, awake);
    if (reducedMotion()) {
      own(0, 0, true);
      return;
    }
    frames.add(own);
    return () => void frames.delete(own);
  }, []);
}
