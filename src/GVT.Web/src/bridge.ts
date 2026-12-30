// 和程序端 WebUi/Bridge.cs 对应：按编号保存一份界面状态，属性变了只更新变了的。
import { useSyncExternalStore } from "react";

export type Ref = { $: number };
/** 任意 ViewModel / 记录；带 __id（有通知的对象）或 $id（嵌在里面的记录）。 */
export type Obj = any;

type Node = { value: any; listeners: Set<() => void> };

const nodes = new Map<number, Node>();
let roots: Record<string, number> = {};
const rootListeners = new Set<() => void>();
const channels = new Map<string, Set<(data: any) => void>>();
const replies = new Map<number, (data: any) => void>();
let nextRid = 1;

const host = (window as any).chrome?.webview;
const post = (m: unknown) => host?.postMessage(m);

function node(id: number) {
  let n = nodes.get(id);
  if (!n) nodes.set(id, (n = { value: undefined, listeners: new Set() }));
  return n;
}

function apply(objs: any[]) {
  const changed: Node[] = [];
  for (const o of objs) {
    const n = node(o.id);
    if (o.list) {
      n.value = o.list;
      n.value.__id = o.id;
    } else {
      n.value = { ...n.value, ...o.props, __id: o.id };
    }
    changed.push(n);
  }
  for (const n of changed) n.listeners.forEach((f) => f());
}

export function emit(channel: string, data?: any) {
  channels.get(channel)?.forEach((f) => f(data));
}

export function listen(channel: string, fn: (data: any) => void): () => void {
  let set = channels.get(channel);
  if (!set) channels.set(channel, (set = new Set()));
  set.add(fn);
  return () => void set!.delete(fn);
}

export function connect() {
  host?.addEventListener("message", (e: MessageEvent) => {
    const m = e.data;
    if (m.t === "init") {
      roots = m.roots;
      apply(m.objs);
      rootListeners.forEach((f) => f());
    } else if (m.t === "sync") apply(m.objs);
    else if (m.t === "reply") {
      replies.get(m.rid)?.(m.data);
      replies.delete(m.rid);
    } else emit(m.t, m.data);
  });
  // 侧键在游戏里是快捷键：网页不要拿它前进后退
  for (const type of ["mousedown", "mouseup"])
    window.addEventListener(type, (e) => ((e as MouseEvent).button >= 3 ? e.preventDefault() : null), true);
  window.addEventListener("dragover", (e) => e.preventDefault());
  window.addEventListener("drop", (e) => e.preventDefault());
  post({ t: "ready" });
}

export const idOf = (o: Obj): number => o?.__id ?? o?.$id ?? o?.$;

export function useReady() {
  return useSyncExternalStore(
    (f) => (rootListeners.add(f), () => void rootListeners.delete(f)),
    () => Object.keys(roots).length > 0,
  );
}

/** 按引用取对象（或列表），变化时重新渲染。 */
export function useVm<T = Obj>(ref: Ref | Obj | undefined | null): T {
  const id = ref ? idOf(ref) : 0;
  return useSyncExternalStore(
    (f) => {
      const n = node(id);
      n.listeners.add(f);
      return () => void n.listeners.delete(f);
    },
    () => node(id).value,
  ) as T;
}

export const useRoot = <T = Obj>(name: string): T => useVm<T>({ $: roots[name] });
export const getRoot = (name: string): Obj => nodes.get(roots[name])?.value;

export const set = (target: Obj, prop: string, value: unknown) => post({ t: "set", id: idOf(target), prop, value: toWire(value) });

export const cmd = (target: Obj, name: string, arg?: unknown) => post({ t: "cmd", id: idOf(target), name, arg: toWire(arg) });

export const act = (name: string, arg?: unknown) => post({ t: "act", name, arg: toWire(arg) });

export function call<T = any>(name: string, arg?: unknown): Promise<T> {
  const rid = nextRid++;
  return new Promise((resolve) => {
    replies.set(rid, resolve);
    post({ t: "act", name, arg: toWire(arg), rid });
  });
}

function toWire(v: any): any {
  if (v && typeof v === "object" && idOf(v) !== undefined) return { $ref: idOf(v) };
  return v ?? null;
}

/** 拖进来的文件：完整路径只有程序端拿得到，随消息把文件对象带过去。 */
export function dropFiles(files: File[]) {
  host?.postMessageWithAdditionalObjects?.({ t: "drop" }, files);
}

export const can = (command: any) => !!command?.$cmd;
