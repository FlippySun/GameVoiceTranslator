// Ctrl+K 命令面板：找页面、直接做事。
import { Command } from "cmdk";
import { ArrowRight, BookText, History, Languages, Mic, Moon, Palette as PaletteIcon, Play, RefreshCw, Search, Square, Sun, Trash2, Volume2, Wallet, Sparkles, Plus, FolderOpen, PackageOpen, Move, UserRound } from "lucide-react";
import { act, cmd, getRoot, set, useRoot, useVm } from "../bridge.ts";
import { PAGES, STYLES } from "../App.tsx";
import { t } from "../i18n.ts";
import { fire } from "../ui.ts";

export function Palette({ open, onOpenChange }: { open: boolean; onOpenChange: (open: boolean) => void }) {
  return (
    <Command.Dialog open={open} onOpenChange={onOpenChange} label={t("搜索功能…")} className="palette" contentClassName="palette-wrap" overlayClassName="overlay" loop>
      {open && <Commands close={() => onOpenChange(false)} />}
    </Command.Dialog>
  );
}

function Commands({ close }: { close: () => void }) {
  const shell = useRoot("shell");
  const home = useRoot("home");
  const terms = useRoot("terms");
  const packs = useVm<any[]>(terms.Packs) ?? [];
  const item = (label: string, Icon: any, run: () => void, keywords: string[] = [], id = label) => (
    <Command.Item
      key={id}
      value={id}
      keywords={[label, ...keywords]}
      onSelect={() => {
        close();
        // 等面板关掉、焦点还回去再做
        setTimeout(run, 60);
      }}
    >
      <Icon size={15} strokeWidth={1.8} />
      <span>{label}</span>
    </Command.Item>
  );
  const go = (page: string, then?: () => void) => () => {
    act("nav", page);
    then?.();
  };
  const roles: [string, string][] = [
    ["SpeakLanguage", "我说"],
    ["SendLanguage", "队友听"],
    ["MateLanguage", "队友说"],
    ["HearLanguage", "我听"],
  ];
  return (
    <>
      <div className="palette-input">
        <Search size={16} />
        <Command.Input placeholder={t("搜索功能…")} />
        <kbd>Esc</kbd>
      </div>
      <Command.List>
        <Command.Empty>{t("没有找到")}</Command.Empty>
        <Command.Group heading={t("常用")}>
          {item(home.Running ? t("停止翻译") : t("开始翻译"), home.Running ? Square : Play, () => cmd(home, "PowerCommand"), ["start", "stop"], "power")}
          {item(home.SendOn ? t("关闭：我说的话翻译给队友") : t("打开：我说的话翻译给队友"), Mic, () => set(home, "SendOn", !home.SendOn), ["send"], "send")}
          {item(home.ReceiveOn ? t("关闭：翻译播报") : t("打开：翻译播报"), Volume2, () => set(home, "ReceiveOn", !home.ReceiveOn), ["receive"], "receive")}
          {item(t("历史记录"), History, go("home", () => cmd(home, "HistoryCommand")))}
          {item(t("清空对话"), Trash2, go("home", () => cmd(home, "ClearTimelineCommand")))}
          {item(t("花费与上限"), Wallet, () => fire("budget"), ["budget", "cost"])}
          {item(t("试音"), Mic, go("setup", () => cmd(getRoot("setup"), "SoundCheckCommand")))}
        </Command.Group>
        <Command.Group heading={t("页面")}>
          {PAGES.map((p) => item(t(p.title), ArrowRight, go(p.id), [p.id], `page-${p.id}`))}
        </Command.Group>
        <Command.Group heading={t("外观")}>
          {STYLES.map((s) => item(t("风格：{0}", t(s.label)), PaletteIcon, () => act("theme", { style: s.value }), ["theme", s.value], `style-${s.value}`))}
          {shell.UiMode === "dark"
            ? item(t("切换到浅色"), Sun, () => act("theme", { mode: "light" }), ["light"], "mode")
            : item(t("切换到深色"), Moon, () => act("theme", { mode: "dark" }), ["dark"], "mode")}
        </Command.Group>
        <Command.Group heading={t("语言")}>
          {roles.flatMap(([prop, role]) =>
            (home.LanguageChoices ?? [])
              .filter((c: any) => c.Code !== home[prop])
              .map((c: any) => item(`${t(role)} → ${c.Name}`, Languages, () => set(home, prop, c.Code), [c.Code], `${prop}-${c.Code}`)),
          )}
        </Command.Group>
        <Command.Group heading={t("术语")}>
          {packs.map((p: any) => item(t("术语：{0}", p.Name), BookText, () => set(terms, "SelectedPack", p), [p.Id], `pack-${p.Id}`))}
          {item(t("新增术语"), Plus, go("terms", () => cmd(terms, "AddTermCommand")))}
          {item(t("我和队友"), UserRound, go("terms", () => cmd(terms, "OpenPlayersCommand")))}
        </Command.Group>
        <Command.Group heading={t("其他")}>
          {item(t("调整位置和大小"), Move, go("overlay", () => cmd(getRoot("overlay"), "ToggleEditCommand")), ["overlay"])}
          {item(t("添加音频"), Plus, go("soundboard", () => cmd(getRoot("soundboard"), "AddCommand")))}
          {item(t("检查更新"), RefreshCw, go("settings", () => cmd(getRoot("settings"), "CheckUpdateCommand")))}
          {item(t("查看新功能"), Sparkles, () => cmd(getRoot("settings"), "ShowWhatsNewCommand"))}
          {item(t("打开日志文件夹"), FolderOpen, () => cmd(getRoot("diag"), "OpenLogsCommand"))}
          {item(t("导出反馈包"), PackageOpen, go("diag", () => cmd(getRoot("diag"), "ExportCommand")))}
        </Command.Group>
      </Command.List>
    </>
  );
}
