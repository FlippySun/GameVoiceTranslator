// 启动动画：弧线甩着画出来，眼睛睁开左右张望，logo 边转边换四种形态，最后眼睛变回声波条。约 2.8 秒，点一下或按任意键跳过。
import { animate } from "animejs";
import { AnimatePresence, motion, useReducedMotion } from "motion/react";
import { useEffect, useRef, useState } from "react";
import { t } from "../i18n.ts";
import { Logo, morph, type Rig } from "./logo.tsx";

export function Splash({ onDone }: { onDone: () => void }) {
  const [show, setShow] = useState(true);
  const rig = useRef<Rig | null>(null);
  const reduced = useReducedMotion();

  useEffect(() => {
    const s = rig.current!;
    const timers: ReturnType<typeof setTimeout>[] = [];
    const at = (ms: number, f: () => void) => timers.push(setTimeout(f, ms));
    if (reduced) at(500, () => setShow(false));
    else {
      Object.assign(s, { scripted: true, draw: 0, open: 0.04, angle: -540 });
      animate(s, { draw: 1, duration: 820, ease: "inOutQuart" });
      animate(s, { angle: 0, duration: 1000, ease: "outCubic" });
      const look = (gx: number, gy = 0) => animate(s, { gx, gy, duration: 170, ease: "outQuad" });
      const blink = () => animate(s, { open: [{ to: 0.08, duration: 80 }, { to: 1, duration: 130 }] });
      at(380, () => animate(s, { open: 1, duration: 260, ease: "outBack(2.5)" }));
      at(660, () => look(-6.5, -1));
      at(880, () => look(6.5, -1));
      at(1090, () => look(0));
      at(1130, blink);
      // 换形态时每次带半圈
      (["bold", "thin", "bubble", "main"] as const).forEach((shape, i) =>
        at(1150 + i * 330, () => {
          morph(s, shape, 330, "outBack(2)");
          animate(s, { angle: (i + 1) * 180, duration: 320, ease: "outBack(1.6)" });
          animate(s, { wide: [{ to: i % 2 ? 0.55 : 1.3, duration: 110 }, { to: 1, duration: 200 }] });
        }),
      );
      // 气泡形态时开口说话
      at(1800, () => {
        animate(s, { eyes: 0, duration: 220, ease: "outQuad" });
        animate(s, { fake: [{ to: 0.85, duration: 180 }, { to: 0.8, duration: 420 }, { to: 0, duration: 260 }] });
      });
      at(2750, () => setShow(false));
    }
    const skip = () => setShow(false);
    window.addEventListener("keydown", skip);
    return () => {
      timers.forEach(clearTimeout);
      window.removeEventListener("keydown", skip);
    };
  }, []);

  return (
    <AnimatePresence onExitComplete={onDone}>
      {show && (
        <motion.div className="splash" onClick={() => setShow(false)} exit={{ opacity: 0 }} transition={{ duration: 0.35 }}>
          <motion.div className="splash-logo" initial={{ scale: 0.7 }} animate={{ scale: 1 }} exit={{ scale: 1.35 }} transition={{ duration: 0.45, ease: "easeOut" }}>
            <span className="halo" />
            <Logo size={188} state="intro" rigRef={rig} />
          </motion.div>
          <motion.h1 initial={{ opacity: 0, y: 10, letterSpacing: "0.5em" }} animate={{ opacity: 1, y: 0, letterSpacing: "0.18em" }} transition={{ delay: reduced ? 0 : 0.5, duration: 0.8, ease: "easeOut" }}>
            {t("游戏双译")}
          </motion.h1>
          <motion.i className="splash-bar" initial={{ scaleX: 0 }} animate={{ scaleX: 1 }} transition={{ duration: reduced ? 0.5 : 2.75, ease: "easeInOut" }} />
        </motion.div>
      )}
    </AnimatePresence>
  );
}
