import { MotionConfig, motion } from "motion/react";
import { BarChart3, BookText, Home, Keyboard, MonitorSpeaker, Moon, Music2, Search, Settings, Square, Stethoscope, Sun, Volume2, Minus, X, Copy } from "lucide-react";
import { useEffect, useState, type ComponentType } from "react";
import { DarkModeSwitch } from "react-toggle-dark-mode";
import { act, listen, useReady, useRoot } from "./bridge.ts";
import { loadLanguage, t, useLanguageVersion } from "./i18n.ts";
import { useUi } from "./ui.ts";
import { Backdrop, logoState } from "./components/fx.tsx";
import { Logo } from "./components/logo.tsx";
import { Tip } from "./components/kit.tsx";
import { Guard } from "./components/Guard.tsx";
import { Palette } from "./components/Palette.tsx";
import { Splash } from "./components/Splash.tsx";
import { Dialogs } from "./dialogs/Dialogs.tsx";
import { BudgetPill, Notice, Toast, UpdateBanner } from "./dialogs/Floating.tsx";
import HomePage from "./pages/Home.tsx";
import SetupPage from "./pages/Setup.tsx";
import VoicePage from "./pages/Voice.tsx";
import TermsPage from "./pages/Terms.tsx";
import SoundboardPage from "./pages/Soundboard.tsx";
import OverlayPage from "./pages/Overlay.tsx";
import DataPage from "./pages/Data.tsx";
import SettingsPage from "./pages/Settings.tsx";
import DiagPage from "./pages/Diag.tsx";

export const PAGES: { id: string; title: string; icon: ComponentType<any>; view: ComponentType; group?: number }[] = [
  { id: "home", title: "控制台", icon: Home, view: HomePage },
  { id: "setup", title: "设备与接入", icon: MonitorSpeaker, view: SetupPage },
  { id: "voice", title: "声音", icon: Volume2, view: VoicePage },
  { id: "terms", title: "术语", icon: BookText, view: TermsPage },
  { id: "soundboard", title: "语音包", icon: Music2, view: SoundboardPage },
  { id: "overlay", title: "浮窗与快捷键", icon: Keyboard, view: OverlayPage },
  { id: "data", title: "数据", icon: BarChart3, view: DataPage },
  { id: "settings", title: "设置", icon: Settings, view: SettingsPage, group: 1 },
  { id: "diag", title: "诊断与日志", icon: Stethoscope, view: DiagPage, group: 1 },
];

export const STYLES = [
  { value: "glass", label: "玻璃" },
  { value: "aurora", label: "流光" },
  { value: "minimal", label: "极简" },
];

export default function App() {
  const ready = useReady();
  return ready ? <Shell /> : null;
}

function Shell() {
  const shell = useRoot("shell");
  const home = useRoot("home");
  useLanguageVersion();
  const [palette, setPalette] = useState(false);
  const [active, setActive] = useState(true);
  const [intro, setIntro] = useState(!shell.SkipIntro);

  useEffect(() => {
    document.documentElement.dataset.style = shell.UiStyle;
    document.documentElement.dataset.mode = shell.UiMode;
  }, [shell.UiStyle, shell.UiMode]);

  useEffect(() => {
    document.documentElement.lang = shell.Language;
    loadLanguage(shell.Language);
  }, [shell.Language]);

  useUi("palette", () => setPalette(true));
  useUi("escape", () => setPalette(false));
  useEffect(() => listen("active", setActive), []);
  useEffect(() => {
    document.documentElement.classList.toggle("asleep", !active);
  }, [active]);

  useEffect(() => {
    const onKey = (e: KeyboardEvent) => {
      if ((e.ctrlKey || e.metaKey) && e.key.toLowerCase() === "k") {
        e.preventDefault();
        setPalette((p) => !p);
      } else if (e.key === "Escape") act("escape");
    };
    window.addEventListener("keydown", onKey);
    return () => window.removeEventListener("keydown", onKey);
  }, []);

  const page = PAGES.find((p) => p.id === shell.Page) ?? PAGES[0];
  const View = page.view;

  return (
    <MotionConfig reducedMotion="user">
      <Backdrop />
      <div className="app">
        <TopBar shell={shell} home={home} onSearch={() => setPalette(true)} />
        <Dock page={page.id} />
        <main className={`page page-${page.id}`}>
          <motion.div className="page-inner" key={page.id} initial={{ opacity: 0, y: 12 }} animate={{ opacity: 1, y: 0 }} transition={{ duration: 0.24, ease: "easeOut" }}>
            <Guard>
              <View />
            </Guard>
          </motion.div>
        </main>
      </div>
      <UpdateBanner />
      <Notice />
      <Toast />
      <Guard>
        <Dialogs />
      </Guard>
      <Palette open={palette} onOpenChange={setPalette} />
      {!shell.Maximized && ["n", "s", "w", "e", "nw", "ne", "sw", "se"].map((edge) => (
        <div key={edge} className={`resize resize-${edge}`} onMouseDown={(e) => e.button === 0 && act("resize", edge)} />
      ))}
      {intro && <Splash onDone={() => setIntro(false)} />}
    </MotionConfig>
  );
}

function TopBar({ shell, home, onSearch }: any) {
  return (
    <header className="topbar">
      <div className="brand">
        <Logo size={34} state={logoState(home)} />
        <span>{t("游戏双译")}</span>
      </div>
      <BudgetPill />
      <div className="drag-space" />
      <button type="button" className="search-pill" onClick={onSearch}>
        <Search size={14} />
        <span>{t("搜索功能…")}</span>
        <kbd>Ctrl K</kbd>
      </button>
      <div className="seg small" role="radiogroup" aria-label={t("界面风格")}>
        {STYLES.map((s) => (
          <button type="button" role="radio" aria-checked={shell.UiStyle === s.value} key={s.value} className={shell.UiStyle === s.value ? "on" : ""} onClick={() => act("theme", { style: s.value })}>
            {t(s.label)}
          </button>
        ))}
      </div>
      <Tip text={shell.UiMode === "dark" ? t("切换到浅色") : t("切换到深色")}>
        <span className="mode-switch">
          <DarkModeSwitch checked={shell.UiMode === "dark"} onChange={(dark) => act("theme", { mode: dark ? "dark" : "light" })} size={17} sunColor="currentColor" moonColor="currentColor" />
        </span>
      </Tip>
      <div className="win">
        <button type="button" onClick={() => act("window", "min")} aria-label="minimize">
          <Minus size={15} />
        </button>
        <button type="button" onClick={() => act("window", "max")} aria-label="maximize">
          {shell.Maximized ? <Copy size={12} /> : <Square size={12} />}
        </button>
        <button type="button" className="close" onClick={() => act("window", "close")} aria-label="close">
          <X size={16} />
        </button>
      </div>
    </header>
  );
}

function Dock({ page }: { page: string }) {
  return (
    <nav className="dock glass">
      {PAGES.map((p, i) => (
        <div key={p.id} className="dock-slot">
          {p.group && !PAGES[i - 1].group && <hr />}
          <Tip text={t(p.title)}>
            <button type="button" className={page === p.id ? "on" : ""} aria-label={t(p.title)} aria-current={page === p.id} onClick={() => act("nav", p.id)}>
              {page === p.id && <motion.i layoutId="dock-on" className="dock-on" transition={{ type: "spring", stiffness: 420, damping: 34 }} />}
              <p.icon size={19} strokeWidth={1.7} />
            </button>
          </Tip>
        </div>
      ))}
    </nav>
  );
}
