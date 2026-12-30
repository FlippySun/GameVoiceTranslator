// 本局总结、更新后的新功能、试音向导。
import { Check, Circle, Copy, Download, ListChecks, Play, X } from "lucide-react";
import { can, cmd, useRoot } from "../bridge.ts";
import { Btn, Modal, Tip } from "../components/kit.tsx";
import { t } from "../i18n.ts";
import { Glyph } from "./Floating.tsx";

export function SessionDialog() {
  const vm = useRoot("session");
  const stat = (label: string, value: string) => (
    <div className="mini-stat">
      <span>{label}</span>
      <b>{value}</b>
    </div>
  );
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CloseCommand")}
      title={t("本局总结")}
      sub={vm.TimeText}
      className="wide-dialog"
      footer={
        <>
          {vm.HasSpeech && (
            <Tip text={t("把这一局的录音重听一遍，挑出最可能听错的几句")}>
              <Btn icon={<ListChecks size={14} />} onClick={() => cmd(vm, "ReviewCommand")}>
                {t("复盘这一局")}
              </Btn>
            </Tip>
          )}
          {vm.HasLines && (
            <Btn icon={<Download size={14} />} onClick={() => cmd(vm, "ExportCommand")}>
              {t("导出记录")}
            </Btn>
          )}
          <div className="spacer" />
          <Btn kind="primary" onClick={() => cmd(vm, "CloseCommand")}>
            {t("完成")}
          </Btn>
        </>
      }
    >
      <div className="mini-stats">
        {stat(t("时长"), vm.DurationText)}
        {stat(t("花费"), vm.CostText)}
        {stat(t("队友句数"), vm.MateCountText)}
        {stat(t("我的句数"), vm.MeCountText)}
      </div>
      <p className="dim pre">{vm.DetailText}</p>
      {vm.HasLines && (
        <div className="subpanel">
          <div className="row">
            <h4>{t("AI 总结")}</h4>
            <span className="faint grow">{vm.SummaryNote}</span>
            {vm.HasSummary && (
              <Btn kind="ghost" icon={<Copy size={13} />} onClick={() => cmd(vm, "CopySummaryCommand")}>
                {t("复制")}
              </Btn>
            )}
            <Btn kind="primary" disabled={!can(vm.SummarizeCommand)} onClick={() => cmd(vm, "SummarizeCommand")}>
              {vm.SummarizeText}
            </Btn>
          </div>
          {vm.HasSummary && <textarea className="field summary" readOnly value={vm.SummaryText} />}
          {vm.SummaryError && <p className="error-text">{vm.SummaryError}</p>}
        </div>
      )}
    </Modal>
  );
}

export function WhatsNewDialog() {
  const vm = useRoot("whatsNew");
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CloseCommand")}
      title={t("新功能")}
      sub={vm.VersionText}
      footer={
        <>
          <Btn kind="ghost" onClick={() => cmd(vm, "OpenChangelogCommand")}>
            {t("完整更新日志")}
          </Btn>
          <div className="spacer" />
          <Btn kind="primary" onClick={() => cmd(vm, "CloseCommand")}>
            {t("知道了")}
          </Btn>
        </>
      }
    >
      {(vm.Items ?? []).map((h: any, i: number) => (
        <div className="highlight" key={i}>
          <span>
            <Glyph code={h.Icon} />
          </span>
          <div>
            <b>{h.Title}</b>
            <p className="dim">{h.Text}</p>
          </div>
        </div>
      ))}
    </Modal>
  );
}

export function SoundCheckDialog() {
  const vm = useRoot("soundCheck");
  const line = (l: any) =>
    l && (
      <div className={`check-line ${l.State}`}>
        {l.State === "ok" ? <Check size={16} /> : l.State === "bad" ? <X size={16} /> : <Circle size={14} />}
        <span>{l.Text}</span>
      </div>
    );
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CloseCommand")}
      title={t("试音")}
      footer={
        <>
          {vm.Step > 0 && <Btn onClick={() => cmd(vm, "BackCommand")}>{t("上一步")}</Btn>}
          <div className="spacer" />
          <Btn kind={vm.NextPrimary ? "primary" : ""} onClick={() => cmd(vm, "NextCommand")}>
            {vm.NextText}
          </Btn>
        </>
      }
    >
      <div className="wizard-steps">
        {(vm.Steps ?? []).map((s: any, i: number) => (
          <div key={i} className={`wizard-step ${s.Passed ? "passed" : ""} ${s.Current ? "current" : ""}`}>
            <i>{s.Passed ? <Check size={12} /> : i + 1}</i>
            <span>{s.Name}</span>
          </div>
        ))}
      </div>
      <h4>{vm.Title}</h4>
      <p className="pre">{vm.Description}</p>
      <p className="faint">{vm.DeviceText}</p>
      <div className="level big">
        <i style={{ width: `${Math.max(0, Math.min(1, ((vm.Level ?? -120) + 60) / 60)) * 100}%` }} />
      </div>
      {vm.PlayText && (
        <Btn icon={<Play size={13} fill="currentColor" />} disabled={!vm.CanPlay} onClick={() => cmd(vm, "PlayCommand")}>
          {vm.PlayText}
        </Btn>
      )}
      {line(vm.Line1)}
      {line(vm.Line2)}
    </Modal>
  );
}
