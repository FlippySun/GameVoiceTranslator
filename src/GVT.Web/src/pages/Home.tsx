import { AlertTriangle, Flag, History, Loader2, MessagesSquare, Play, Square, Trash2, Wallet } from "lucide-react";
import { AnimatePresence, motion } from "motion/react";
import { memo, useEffect, useRef } from "react";
import { act, cmd, set, useRoot, useVm, type Obj, type Ref } from "../bridge.ts";
import { Wave, logoState } from "../components/fx.tsx";
import { Logo } from "../components/logo.tsx";
import { audio, useFrame } from "../components/motion.ts";
import { Btn, Help, Segmented, Select, Slider, Tip, Toggle } from "../components/kit.tsx";
import { t, useLanguageVersion } from "../i18n.ts";
import { useUi } from "../ui.ts";

export default function HomePage() {
  const home = useRoot("home");
  const shell = useRoot("shell");
  const orb = useRef<HTMLButtonElement>(null);
  const beat = useRef(0);
  useFrame(() => {
    const level = Math.max(audio.mic.value, audio.mate.value);
    const next = Math.min(1, level + 0.6 * Math.max(audio.mic.hit, audio.mate.hit));
    if (Math.abs(next - beat.current) < 0.01) return;
    beat.current = next;
    orb.current?.style.setProperty("--beat", next.toFixed(3));
  });
  return (
    <div className="home">
      <AnimatePresence>
        {home.HasWarning && (
          <motion.div className="warning" initial={{ opacity: 0, y: -8 }} animate={{ opacity: 1, y: 0 }} exit={{ opacity: 0, y: -8 }}>
            <AlertTriangle size={16} />
            <span>{home.Warning}</span>
            {home.ShowExtendBudget && (
              <Btn kind="primary" onClick={() => cmd(home, "ExtendBudgetCommand")}>
                {t("再加 ¥5 继续")}
              </Btn>
            )}
          </motion.div>
        )}
      </AnimatePresence>

      <section className="stage">
        <Channel home={home} side="me" />
        <div className="core">
          <Tip text={t("开始 / 停止翻译")}>
            <button type="button" ref={orb} className={`orb ${logoState(home)}`} onClick={() => cmd(home, "PowerCommand")} aria-label={t("开始 / 停止翻译")}>
              <span className="ripple" />
              <span className="ripple second" />
              <span className="halo" />
              <span className="disc">
                <Logo size={136} state={logoState(home)} showoff />
              </span>
            </button>
          </Tip>
          <h1>{home.HeroTitle}</h1>
          <Tip text={t("当前游戏术语包，点击切换或修改术语")}>
            <button type="button" className="pack" onClick={() => cmd(home, "OpenTermsCommand")}>
              {home.HeroPackText}
            </button>
          </Tip>
          <div className="stats">
            <Wallet size={11} />
            <span>{shell.Budget && <BudgetStats budget={shell.Budget} />}</span>
          </div>
        </div>
        <Channel home={home} side="mate" />
      </section>

      <Conversation home={home} />
    </div>
  );
}

function BudgetStats({ budget }: { budget: Ref }) {
  const b = useVm(budget);
  return (
    <>
      {b.Session !== "—" ? `${b.Session} · ` : ""}
      {b.LimitText}
    </>
  );
}

function Channel({ home, side }: { home: Obj; side: "me" | "mate" }) {
  const me = side === "me";
  const languages = (home.LanguageChoices ?? []).map((c: any) => ({ value: c.Code, label: c.Name }));
  const lang = (prop: string, label: string, help?: string) => (
    <Tip text={help}>
      <div className="lang">
        <small>{label}</small>
        <Select className="lang-select" value={home[prop]} options={languages} onChange={(v) => set(home, prop, v)} />
      </div>
    </Tip>
  );
  const mateHelp = t("队友主要说的语言。每句话仍会自动判断语种，判断和这里不一致时再核对一遍。");
  const volume = me ? "SendVolume" : "ReceiveVolume";
  return (
    <div className={`channel ${side}`}>
      <div className="who">
        <i className={`dot ${me ? home.SendDot : home.RecvDot}`} />
        <b>{me ? t("我 → 队友") : t("队友 → 我")}</b>
        <span className="stage-text">{me ? home.SendStage : home.RecvStage}</span>
      </div>
      <div className="sub">{me ? home.SendSub : home.RecvSub}</div>
      <div className="langs">
        {me ? lang("SpeakLanguage", t("我说")) : lang("MateLanguage", t("队友说"), mateHelp)}
        <span className="arrow">→</span>
        {me ? lang("SendLanguage", t("队友听")) : lang("HearLanguage", t("我听"))}
      </div>
      <Wave channel={me ? "mic" : "source"} mirrored={!me} />
      <Tip text={me ? t("译音和按住说的原声一起调。调得太低时，游戏的开放麦克风可能收不到。") : t("队友原声和翻译播报一起调。")}>
        <div className="volume">
          <span>{me ? t("队友听到的音量") : t("我听到的音量")}</span>
          <Slider value={home[volume]} min={0} max={2} step={0.05} onChange={(v: number) => set(home, volume, v)} />
          <b>{me ? home.SendVolumeText : home.ReceiveVolumeText}</b>
        </div>
      </Tip>
      <div className="hint">
        <b>{me ? home.SendLatency : home.RecvLatency}</b>
        <span>{me ? home.SendHint : home.RecvHint}</span>
      </div>
      <div className="foot">
        <Toggle checked={me ? home.SendOn : home.ReceiveOn} onChange={(v: boolean) => set(home, me ? "SendOn" : "ReceiveOn", v)}>
          {me ? home.SendToggleText : t("翻译播报")}
          <kbd>{(me ? home.SendKeyText : home.ReceiveKeyText)?.trim()}</kbd>
        </Toggle>
        {!me && (
          <div className="listen">
            <Segmented
              className="small"
              value={home.ListenMode}
              options={[
                { value: "TranslationFirst", label: t("译音为主") },
                { value: "Both", label: t("原声 + 译音") },
              ]}
              onChange={(v) => set(home, "ListenMode", v)}
            />
            <Help text={home.ListenTip} />
          </div>
        )}
      </div>
    </div>
  );
}

function Conversation({ home }: { home: Obj }) {
  const items = useVm<Ref[]>(home.Items) ?? [];
  const list = useRef<HTMLDivElement>(null);
  const stick = useRef(true);
  const count = useRef(0);

  useUi("timelineTop", () => {
    stick.current = false;
    list.current?.scrollTo({ top: 0 });
  });

  // 有新的话就滚到底；正在往上翻看时，同一句的字变多不打扰
  useEffect(() => {
    const el = list.current;
    if (!el) return;
    if (items.length > count.current) stick.current = true;
    count.current = items.length;
    const follow = () => stick.current && el.scrollTo({ top: el.scrollHeight });
    follow();
    const observer = new ResizeObserver(follow);
    for (const child of Array.from(el.children).slice(-3)) observer.observe(child);
    observer.observe(el);
    return () => observer.disconnect();
  }, [items]);

  return (
    <section className="talk glass">
      <header>
        <h3>{t("对话")}</h3>
        <span className="legend me">{t("我")}</span>
        <span className="legend mate">{t("队友")}</span>
        <div className="tools">
          <Tip text={t("打开以前某一局的翻译记录，逐句反馈纠错")}>
            <Btn kind="ghost" icon={<History size={14} />} onClick={() => cmd(home, "HistoryCommand")}>
              {t("历史记录")}
            </Btn>
          </Tip>
          <Btn kind="ghost" icon={<Trash2 size={14} />} onClick={() => cmd(home, "ClearTimelineCommand")}>
            {t("清空")}
          </Btn>
        </div>
      </header>
      {home.TimelineEmpty ? (
        <div className="empty">
          <MessagesSquare size={30} strokeWidth={1.3} />
          <p>{t("还没有对话")}</p>
        </div>
      ) : (
        <div
          className="talk-list"
          ref={list}
          onScroll={(e) => {
            const el = e.currentTarget;
            stick.current = el.scrollHeight - el.scrollTop - el.clientHeight < 40;
          }}
        >
          {items.map((r, i) => (
            <Line key={r.$} itemRef={r} id={r.$} home={home} latest={i === items.length - 1} />
          ))}
        </div>
      )}
    </section>
  );
}

const Line = memo(
  function Line({ itemRef, home, latest }: { itemRef: Ref; id: number; home: Obj; latest: boolean }) {
    const item = useVm(itemRef);
    useLanguageVersion(); // 这一行有缓存：换界面语言时自己重画
    if (!item) return null;
    if (item.IsSystem)
      return (
        <div className={`line system ${item.IsError ? "error" : ""}`}>
          <span>{item.Primary}</span>
          <small>{item.TimeText}</small>
        </div>
      );
    return (
      <div className={`line ${item.IsMe ? "me" : "mate"} ${latest ? "latest" : ""} ${item.IsFaded ? "faded" : ""} ${item.IsError ? "error" : ""} ${item.AskedYou ? "asked" : ""}`}>
        <div className="meta">
          <Tip text={item.WhoTip}>
            <button type="button" className="who-chip" style={{ "--who": item.WhoBrush } as any} onClick={() => item.IsMate && act("speaker", item)}>
              {item.Who}
            </button>
          </Tip>
          {item.Route && <span className="route">{item.Route}</span>}
          {item.AskedYou && <span className="asked-tag">{t("在找你")}</span>}
          {item.IsBusy && <Loader2 size={12} className="spin" />}
          <span className="state">{item.StateText}</span>
          <span className="time">{item.TimeText}</span>
          <button type="button" className={`feedback ${item.HasFeedback ? "has" : ""}`} onClick={() => cmd(home, "FeedbackCommand", item)}>
            <Flag size={11} />
            {item.FeedbackText}
          </button>
        </div>
        <div className="body">
          <div className="text">
            <p className="primary" lang={item.PrimaryCulture}>
              {item.Primary}
              {item.PendingTail && <span className="tail">{item.PendingTail}</span>}
            </p>
            {item.HasSecondary && (
              <p className="secondary" lang={item.SecondaryCulture}>
                {item.Secondary}
              </p>
            )}
          </div>
          {item.HasAudio && (
            <Tip text={item.PlayTip}>
              <button type="button" className={`play ${item.IsPlaying ? "on" : ""}`} onClick={() => cmd(home, "PlayCommand", item)}>
                {item.IsPlaying ? <Square size={12} fill="currentColor" /> : <Play size={13} fill="currentColor" />}
              </button>
            </Tip>
          )}
        </div>
      </div>
    );
  },
  (a, b) => a.id === b.id && a.latest === b.latest,
);
