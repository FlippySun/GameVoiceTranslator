// 界面文字以中文为键，和程序端共用 src/GVT.Core/Localization 里的四张表。
import { useSyncExternalStore } from "react";
import { call } from "./bridge.ts";

let table: Record<string, string> = {};
let version = 0;
const listeners = new Set<() => void>();

export async function loadLanguage(language: string) {
  table = (await call<Record<string, string>>("strings", language)) ?? {};
  version++;
  listeners.forEach((f) => f());
}

export const useLanguageVersion = () =>
  useSyncExternalStore(
    (f) => (listeners.add(f), () => void listeners.delete(f)),
    () => version,
  );

export function t(key: string, ...args: unknown[]): string {
  const text = table[key] ?? key;
  return args.length ? text.replace(/\{(\d+)\}/g, (_, i) => String(args[+i] ?? "")) : text;
}
