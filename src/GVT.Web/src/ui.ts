// 程序端让网页做的一次性动作（聚焦、滚动）。目标页面可能还没显示出来：记下来，挂载后再做。
import { useEffect, useRef } from "react";
import { listen } from "./bridge.ts";

type Intent = { arg: any; at: number };
const pending = new Map<string, Intent>();
// 同一个动作可能有几处要响应（比如“收起弹层”）
const handlers = new Map<string, Set<(arg: any) => void>>();

export function initUi() {
  listen("ui", ({ name, arg }) => fire(name, arg));
}

export function fire(name: string, arg?: any) {
  const h = handlers.get(name);
  if (h?.size) h.forEach((f) => f(arg));
  else pending.set(name, { arg, at: Date.now() });
}

export function useUi(name: string, handler: (arg: any) => void) {
  const latest = useRef(handler);
  latest.current = handler;
  useEffect(() => {
    const own = (a: any) => latest.current(a);
    let set = handlers.get(name);
    if (!set) handlers.set(name, (set = new Set()));
    set.add(own);
    const p = pending.get(name);
    if (p && Date.now() - p.at < 1500) {
      pending.delete(name);
      // 等页面排版完
      setTimeout(() => latest.current(p.arg), 60);
    }
    return () => void set.delete(own);
  }, [name]);
}
