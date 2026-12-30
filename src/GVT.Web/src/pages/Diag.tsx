import { FolderOpen, PackageOpen } from "lucide-react";
import { useEffect, useRef } from "react";
import { cmd, set, useRoot, useVm } from "../bridge.ts";
import { Btn, Card, PageTitle, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";

export default function DiagPage() {
  const vm = useRoot("diag");
  const lines = useVm<string[]>(vm.Lines) ?? [];
  const log = useRef<HTMLDivElement>(null);
  const stick = useRef(true);
  useEffect(() => {
    if (stick.current && log.current) log.current.scrollTop = log.current.scrollHeight;
  }, [lines]);
  return (
    <div className="diag">
      <PageTitle title={t("诊断与日志")} help={t("导出反馈包，查看运行日志。")}>
        <Btn kind="ghost" icon={<FolderOpen size={14} />} onClick={() => cmd(vm, "OpenLogsCommand")}>
          {t("打开日志文件夹")}
        </Btn>
      </PageTitle>
      <Card title={t("反馈")} help={t("在对话记录中可对单句反馈问题或改正术语。\n反馈包含标记的句子、当天运行日志和我的术语，其中有对话内容，分享前请确认。不含 API Key。")}>
        <p className="dim">{vm.FeedbackCountText}</p>
        <div className="row">
          <Toggle checked={vm.ExportAudio} onChange={(v: boolean) => set(vm, "ExportAudio", v)}>
            {t("包含录音")}
          </Toggle>
          <div className="spacer" />
          <Btn kind="primary" icon={<PackageOpen size={14} />} onClick={() => cmd(vm, "ExportCommand")}>
            {t("导出反馈包")}
          </Btn>
        </div>
      </Card>
      <Card title={t("运行日志")} className="log-card">
        {lines.length === 0 ? (
          <p className="dim">{t("暂无日志")}</p>
        ) : (
          <div
            className="log"
            ref={log}
            onScroll={(e) => {
              const el = e.currentTarget;
              stick.current = el.scrollHeight - el.scrollTop - el.clientHeight < 30;
            }}
          >
            {lines.map((line, i) => (
              <div key={i}>{line}</div>
            ))}
          </div>
        )}
      </Card>
    </div>
  );
}
