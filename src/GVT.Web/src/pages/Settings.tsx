import { Moon, Sparkles, Sun, Trash2 } from "lucide-react";
import { act, can, cmd, set, useRoot } from "../bridge.ts";
import { STYLES } from "../App.tsx";
import { Btn, Card, Help, PageTitle, Segmented, Select, Toggle } from "../components/kit.tsx";
import { BudgetPicker } from "../dialogs/Floating.tsx";
import { t } from "../i18n.ts";

export default function SettingsPage() {
  const vm = useRoot("settings");
  const shell = useRoot("shell");
  const row = (label: string, control: any, help?: string) => (
    <div className="setting">
      <div className="setting-label">
        <span>{label}</span>
        {help && <Help text={help} />}
      </div>
      {control}
    </div>
  );
  return (
    <>
      <PageTitle title={t("设置")} />
      <div className="grid two top">
        <div className="stack">
          <Card title={t("外观")}>
            {row(t("界面风格"), <Segmented value={shell.UiStyle} options={STYLES.map((s) => ({ value: s.value, label: t(s.label) }))} onChange={(style) => act("theme", { style })} />)}
            {row(
              t("深浅色"),
              <Segmented
                value={shell.UiMode}
                options={[
                  { value: "dark", label: <><Moon size={13} />{t("深色")}</> },
                  { value: "light", label: <><Sun size={13} />{t("浅色")}</> },
                ]}
                onChange={(mode) => act("theme", { mode })}
              />,
            )}
          </Card>

          <Card title={t("常规")}>
            {row(t("界面语言"), <Select value={vm.UiLanguage} options={(vm.UiLanguages ?? []).map((l: any) => ({ value: l.Code, label: l.Name }))} onChange={(v) => set(vm, "UiLanguage", v)} />)}
            {row(
              t("点右上角关闭时"),
              <Segmented
                value={vm.CloseAction}
                options={[
                  { value: "Ask", label: t("每次询问") },
                  { value: "MinimizeToTray", label: t("最小化到托盘") },
                  { value: "Exit", label: t("彻底退出") },
                ]}
                onChange={(v) => set(vm, "CloseAction", v)}
              />,
            )}
            <Toggle checked={vm.RunAsAdmin} onChange={(v: boolean) => set(vm, "RunAsAdmin", v)} help={t("游戏或反作弊以管理员身份运行时需开启，否则按键在游戏里无效。\n开启后，启动时会请求一次 Windows 授权。")}>
              {t("以管理员身份运行")}
            </Toggle>
            {row(t("单次花费上限"), shell.Budget && <BudgetPicker budgetRef={shell.Budget} />, t("每次开始翻译时重新计算。达到上限后暂停翻译，原声不受影响。"))}
          </Card>
        </div>

        <div className="stack">
          <Card title={t("存储")}>
            {row(
              t("日志和录音最多占用"),
              <Segmented
                value={vm.LogsMaxMb}
                options={[
                  { value: 200, label: "200 MB" },
                  { value: 500, label: "500 MB" },
                  { value: 1000, label: "1 GB" },
                  { value: 2000, label: "2 GB" },
                  { value: 0, label: t("不限") },
                ]}
                onChange={(v) => set(vm, "LogsMaxMb", v)}
              />,
              t("超过上限时从最早的文件开始删除，标记过问题的句子会保留。"),
            )}
            <div className="row">
              <span className="dim grow">{vm.LogsSizeText}</span>
              <Btn icon={<Trash2 size={14} />} onClick={() => cmd(vm, "CleanLogsNowCommand")}>
                {t("立即清理")}
              </Btn>
            </div>
            <Toggle checked={vm.SaveAudio} onChange={(v: boolean) => set(vm, "SaveAudio", v)} help={t("保存每句录音，用于复盘和改进识别。仅保存在本机，下次开始翻译时生效。")}>
              {t("保存识别音频")}
            </Toggle>
          </Card>

          <Card title={t("关于与更新")}>
            <p>{vm.VersionText}</p>
            {vm.UpdateCheckText && <p className="dim">{vm.UpdateCheckText}</p>}
            <div className="row wrap">
              <Btn kind="primary" disabled={!vm.CanCheckUpdate || !can(vm.CheckUpdateCommand)} onClick={() => cmd(vm, "CheckUpdateCommand")}>
                {t("检查更新")}
              </Btn>
              <Btn icon={<Sparkles size={14} />} onClick={() => cmd(vm, "ShowWhatsNewCommand")}>
                {t("查看新功能")}
              </Btn>
            </div>
            <Toggle checked={vm.AutoCheck} onChange={(v: boolean) => set(vm, "AutoCheck", v)} help={t("启动时及每天检查一次，是否更新由你决定。")}>
              {t("自动检查更新")}
            </Toggle>
          </Card>
        </div>
      </div>
    </>
  );
}
