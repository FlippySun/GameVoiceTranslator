// 启动动画：弧线画出来，logo 依次变成四种形态，回到主图后淡出。约 2.6 秒，点一下或按任意键跳过。
import { animate, stagger, svg as animeSvg } from "animejs";
import { AnimatePresence, motion, useReducedMotion } from "motion/react";
import { useEffect, useRef, useState } from "react";
import { t } from "../i18n.ts";
import { Logo, morphLogo, type LogoShape } from "./fx.tsx";

export function Splash({ onDone }: { onDone: () => void }) {
  const [show, setShow] = useState(true);
  const logo = useRef<SVGSVGElement>(null);
  const reduced = useReducedMotion();

  useEffect(() => {
    const el = logo.current!;
    const timers: ReturnType<typeof setTimeout>[] = [];
    const at = (ms: number, f: () => void) => timers.push(setTimeout(f, ms));
    if (reduced) at(500, () => setShow(false));
    else {
      const arcs = el.querySelectorAll<SVGPathElement>(".arc");
      animate(animeSvg.createDrawable(arcs), { draw: ["0 0", "0 1"], duration: 650, ease: "inOutQuart" });
      animate(el.querySelectorAll(".head"), { opacity: [0, 1], delay: 480, duration: 220 });
      animate(el.querySelectorAll(".bars rect"), { scaleY: [0, 1], delay: stagger(90, { start: 260 }), duration: 460, ease: "outBack" });
      // 画完以后去掉虚线，变形时弧长会变
      at(680, () => arcs.forEach((p) => p.removeAttribute("stroke-dasharray")));
      (["bold", "thin", "bubble", "main"] as LogoShape[]).forEach((shape, i) => at(760 + i * 380, () => morphLogo(el, shape, 320)));
      at(2300, () => setShow(false));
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
          <motion.div className="splash-logo" exit={{ scale: 1.25 }} transition={{ duration: 0.35 }}>
            <span className="halo" />
            <Logo size={168} state="intro" svgRef={logo} />
          </motion.div>
          <motion.h1 initial={{ opacity: 0, y: 10, letterSpacing: "0.5em" }} animate={{ opacity: 1, y: 0, letterSpacing: "0.18em" }} transition={{ delay: reduced ? 0 : 0.5, duration: 0.8, ease: "easeOut" }}>
            {t("游戏双译")}
          </motion.h1>
          <motion.i className="splash-bar" initial={{ scaleX: 0 }} animate={{ scaleX: 1 }} transition={{ duration: reduced ? 0.5 : 2.3, ease: "easeInOut" }} />
        </motion.div>
      )}
    </AnimatePresence>
  );
}
