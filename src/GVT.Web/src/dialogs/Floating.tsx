// 浮在页面上的东西：花费卡、提示卡、轻提示、更新横幅。
import { CheckCircle2, ExternalLink, Info, Mic, Languages, MessageCircle, Volume2, KeyRound, Monitor, Send, Smile, Palette, BookText, Wrench, Activity, RefreshCw, Play, TriangleAlert, Check, Shield, Settings, Globe, Wallet, X, XCircle, ArrowUpCircle } from "lucide-react";
import { AnimatePresence, motion } from "motion/react";
import { useEffect, useState, type ComponentType } from "react";
import { act, can, cmd, useRoot, useVm, type Ref } from "../bridge.ts";
import { Btn, Help, Pop, Segmented } from "../components/kit.tsx";
import { t } from "../i18n.ts";
import { useUi } from "../ui.ts";

/** 程序端用 Segoe 图标字的码位指定图标。 */
const GLYPHS: Record<number, ComponentType<any>> = {
  0xe774: Globe, 0xe720: Mic, 0xe8c1: Languages, 0xe8bd: MessageCircle, 0xe7f5: Volume2, 0xe8d7: KeyRound,
  0xe772: Monitor, 0xe72c: RefreshCw, 0xe768: Play, 0xe767: Volume2, 0xe7ba: TriangleAlert, 0xe73e: Check,
  0xe7ef: Shield, 0xe713: Settings, 0xe9d9: Activity, 0xe724: Send, 0xe76e: Smile,
  0xe771: Palette, 0xe790: Palette, 0xe82d: BookText, 0xe90f: Wrench,
};

export function Glyph({ code, size = 18 }: { code?: string; size?: number }) {
  const Icon = GLYPHS[code?.charCodeAt(0) ?? 0] ?? Info;
  return <Icon size={size} strokeWidth={1.7} />;
}

export function BudgetPill() {
  const shell = useRoot("shell");
  return shell.Budget ? <Pill budgetRef={shell.Budget} running={shell.Running} status={shell.SideStatus} /> : null;
}

function Pill({ budgetRef, running, status }: { budgetRef: Ref; running: boolean; status: string }) {
  const b = useVm(budgetRef);
  const [open, setOpen] = useState(false);
  const change = (next: boolean) => {
    setOpen(next);
    if (next) act("budgetOpen");
  };
  useUi("budget", () => change(true));
  useUi("escape", () => setOpen(false));
  const line = (label: string, value: string) => (
    <div className="pop-line">
      <span>{label}</span>
      <b>{value}</b>
    </div>
  );
  return (
    <Pop
      open={open}
      onOpenChange={change}
      align="start"
      className="budget-pop"
      trigger={
        <button type="button" className="cost-pill" title={t("点击看花费明细、修改单次花费上限")}>
          <i className={`dot ${running ? "Busy live" : "Off"}`} />
          <span>{status}</span>
          <b>{b.Cost}</b>
          <small>{b.LimitText}</small>
          {b.Used > 0 && <em style={{ width: `${Math.min(1, b.Used) * 100}%` }} className={b.Used > 0.8 ? "hot" : ""} />}
        </button>
      }
    >
      <h4>
        <Wallet size={14} />
        {t("花费")}
      </h4>
      {line(t("本次"), b.Session)}
      {line(t("今天"), b.Today)}
      {line(t("本月"), b.Month)}
      {b.Detail && <p className="dim pre">{b.Detail}</p>}
      <p className="faint">{t("按公开单价估算（未扣免费额度），以阿里云账单为准。")}</p>
      <Btn kind="ghost" onClick={() => cmd(b, "BillingCommand")}>
        {t("打开阿里云费用中心")}
        <ExternalLink size={12} />
      </Btn>
      <hr />
      <div className="row">
        <span>{t("单次花费上限")}</span>
        <Help text={t("每次开始翻译时重新计算。达到上限后暂停翻译，原声不受影响。")} />
      </div>
      <BudgetPicker budgetRef={budgetRef} />
    </Pop>
  );
}

export function BudgetPicker({ budgetRef }: { budgetRef: Ref }) {
  const b = useVm(budgetRef);
  const presets: number[] = b.Presets ?? [];
  const custom = !presets.includes(b.Value);
  const [editing, setEditing] = useState(false);
  const [text, setText] = useState("");
  const [error, setError] = useState(false);
  const apply = () => {
    const v = Number(text.replace(/[¥￥\s]/g, ""));
    if (!text.trim() || !(v >= 0.5 && v <= 1000)) return setError(true);
    act("budget", v);
    setEditing(false);
    setError(false);
  };
  return (
    <div className="budget-picker">
      <Segmented
        className="small"
        value={editing || custom ? "custom" : b.Value}
        options={[
          ...presets.map((p) => ({ value: p, label: p === 0 ? t("不限") : `¥${p}` })),
          { value: "custom", label: custom ? t("自定义 {0}", `¥${b.Value}`) : t("自定义") },
        ]}
        onChange={(v) => {
          if (v === "custom") {
            setText(custom ? String(b.Value) : "");
            setEditing(true);
          } else {
            setEditing(false);
            setError(false);
            act("budget", v);
          }
        }}
      />
      {editing && (
        <div className="row">
          <input className="field grow" autoFocus inputMode="decimal" value={text} onChange={(e) => setText(e.target.value)} onKeyDown={(e) => e.key === "Enter" && apply()} />
          <Btn kind="primary" onClick={apply}>
            {t("确定")}
          </Btn>
        </div>
      )}
      {error && <p className="error-text">{t("请输入 0.5 到 1000 之间的金额")}</p>}
    </div>
  );
}

export function Toast() {
  const shell = useRoot("shell");
  const [shown, setShown] = useState(0);
  useEffect(() => {
    if (!shell.ToastId) return;
    setShown(shell.ToastId);
    const timer = setTimeout(() => setShown(0), 2800);
    return () => clearTimeout(timer);
  }, [shell.ToastId]);
  return (
    <AnimatePresence>
      {shown > 0 && shell.ToastText && (
        <motion.div key={shown} className="toast glass" initial={{ opacity: 0, y: 16 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: 8 }} role="status">
          {shell.ToastText}
        </motion.div>
      )}
    </AnimatePresence>
  );
}

export function Notice() {
  const shell = useRoot("shell");
  return shell.Notice ? <NoticeCard noticeRef={shell.Notice} /> : null;
}

function NoticeCard({ noticeRef }: { noticeRef: Ref }) {
  const n = useVm(noticeRef);
  const Icon = n.Kind === "danger" ? XCircle : n.Kind === "warn" ? TriangleAlert : CheckCircle2;
  return (
    <AnimatePresence>
      {n.IsOpen && (
        <motion.aside className={`notice glass ${n.Kind}`} initial={{ opacity: 0, x: 40 }} animate={{ opacity: 1, x: 0 }} exit={{ opacity: 0, x: 40 }}>
          <header>
            <span className="notice-icon">
              <Icon size={20} />
            </span>
            <div>
              <h4>{n.Title}</h4>
              {n.Sub && <p className="dim">{n.Sub}</p>}
            </div>
            <button type="button" className="icon-btn" title={t("关闭")} onClick={() => cmd(n, "CloseCommand")}>
              <X size={15} />
            </button>
          </header>
          <div className="notice-rows">
            {(n.Rows ?? []).map((r: any, i: number) => (
              <div key={i} className="notice-row">
                <span className={`tone ${r.Tone}`}>
                  <Glyph code={r.Glyph} size={16} />
                </span>
                <div>
                  <b>{r.Title}</b>
                  {r.Detail && <p className="dim">{r.Detail}</p>}
                </div>
                {r.ActionText && (
                  <Btn kind="primary" onClick={() => cmd(r, "Command")}>
                    {r.ActionText}
                  </Btn>
                )}
              </div>
            ))}
          </div>
        </motion.aside>
      )}
    </AnimatePresence>
  );
}

export function UpdateBanner() {
  const shell = useRoot("shell");
  return shell.Update ? <Banner updateRef={shell.Update} /> : null;
}

function Banner({ updateRef }: { updateRef: Ref }) {
  const u = useVm(updateRef);
  return (
    <AnimatePresence>
      {u.IsOpen && (
        <motion.aside className="update glass" initial={{ opacity: 0, y: -24 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -24 }}>
          <div className="update-row">
            <ArrowUpCircle size={20} />
            <div className="grow">
              <h4>{u.Title}</h4>
              {u.Status && <p className="dim">{u.Status}</p>}
            </div>
            <Btn kind="ghost" onClick={() => cmd(u, "NotesCommand")}>
              {t("更新内容")}
            </Btn>
            {u.ShowSkip && (
              <Btn kind="ghost" onClick={() => cmd(u, "SkipCommand")}>
                {t("跳过这个版本")}
              </Btn>
            )}
            {u.ShowLater && (
              <Btn kind="ghost" onClick={() => cmd(u, "LaterCommand")}>
                {u.LaterText || t("稍后")}
              </Btn>
            )}
            {u.ShowPage && <Btn onClick={() => cmd(u, "PageCommand")}>{t("打开下载页")}</Btn>}
            {u.ShowGo && (
              <Btn kind="primary" disabled={!u.GoEnabled || !can(u.GoCommand)} onClick={() => cmd(u, "GoCommand")}>
                {u.GoText || t("更新")}
              </Btn>
            )}
          </div>
          {u.Progress >= 0 && (
            <div className="level">
              <i style={{ width: `${u.Progress * 100}%` }} />
            </div>
          )}
          {u.NotesOpen && <pre className="update-notes">{u.Notes}</pre>}
        </motion.aside>
      )}
    </AnimatePresence>
  );
}
