// 关闭询问、历史记录、单句反馈、队友改名。
import { ChevronRight, ListChecks, Shuffle } from "lucide-react";
import { useEffect } from "react";
import { cmd, set, useVm, type Ref } from "../bridge.ts";
import { Btn, Field, Modal, Tip, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";

export function CloseDialog({ vm }: any) {
  useEffect(() => {
    if (!vm.IsOpen) return;
    // 回车 = 确定（Esc 由弹层处理成取消）
    const onKey = (e: KeyboardEvent) => {
      if (e.key !== "Enter") return;
      e.preventDefault();
      cmd(vm, "ConfirmCommand");
    };
    window.addEventListener("keydown", onKey, true);
    return () => window.removeEventListener("keydown", onKey, true);
  }, [vm.IsOpen]);
  const choice = (exit: boolean, label: string, note?: string) => (
    <button type="button" role="radio" aria-checked={vm.Exit === exit} className={`choice ${vm.Exit === exit ? "on" : ""}`} onClick={() => set(vm, "Exit", exit)}>
      <b>{label}</b>
      {note && <small>{note}</small>}
    </button>
  );
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CancelCommand")}
      title={t("要关闭游戏双译吗？")}
      className="narrow"
      closable={false}
      footer={
        <>
          <Tip text={t("以后可以在“设置”里修改")}>
            <span>
              <Toggle checked={vm.Remember} onChange={(v: boolean) => set(vm, "Remember", v)}>
                {t("不再询问")}
              </Toggle>
            </span>
          </Tip>
          <div className="spacer" />
          <Btn onClick={() => cmd(vm, "CancelCommand")}>{t("取消")}</Btn>
          <Btn kind="primary" onClick={() => cmd(vm, "ConfirmCommand")}>
            {t("确定")}
          </Btn>
        </>
      }
    >
      <div role="radiogroup" className="choices">
        {choice(false, t("最小化到托盘（推荐）"), t("翻译和快捷键照常工作，双击托盘图标重新打开"))}
        {choice(true, t("彻底退出"))}
      </div>
    </Modal>
  );
}

export function HistoryDialog({ vm }: any) {
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CancelCommand")}
      title={t("历史记录")}
      sub={t("选一局，它的翻译记录会放进对话里，可以逐句反馈、改正术语。")}
      footer={
        <>
          <Tip text={t("从以前保存的队友录音里随机抽几句，听一听识别得对不对")}>
            <Btn icon={<Shuffle size={14} />} onClick={() => cmd(vm, "SampleCommand")}>
              {t("随机抽查历史录音")}
            </Btn>
          </Tip>
          <div className="spacer" />
          <Btn onClick={() => cmd(vm, "CancelCommand")}>{t("取消")}</Btn>
        </>
      }
    >
      {(vm.Sessions ?? []).length === 0 ? (
        <p className="dim">{t("还没有历史记录")}</p>
      ) : (
        <div className="history">
          {vm.Sessions.map((s: any, i: number) => (
            <div key={i} className="history-row">
              <button type="button" className="history-open" onClick={() => cmd(s, "OpenCommand")}>
                <b>{s.Time}</b>
                <span className="dim">{s.Count}</span>
                <ChevronRight size={15} />
              </button>
              <Tip text={t("把这一局的录音重听一遍，挑出最可能听错的几句")}>
                <Btn kind="ghost" icon={<ListChecks size={14} />} onClick={() => cmd(s, "ReviewCommand")}>
                  {t("复盘")}
                </Btn>
              </Tip>
            </div>
          ))}
        </div>
      )}
    </Modal>
  );
}

export function FeedbackDialog({ vm }: any) {
  const types = useVm<Ref[]>(vm.Types) ?? [];
  const field = (label: string, prop: string, extra?: any) => (
    <label className="labeled">
      <span className="labeled-head">{label}</span>
      <Field value={vm[prop]} onChange={(v: string) => set(vm, prop, v)} {...extra} />
    </label>
  );
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CancelCommand")}
      title={vm.Title}
      className="feedback-dialog"
      footer={
        <>
          {vm.CanDelete && (
            <Btn kind="danger" onClick={() => cmd(vm, "DeleteCommand")}>
              {t("撤销这条反馈")}
            </Btn>
          )}
          {vm.Error && <span className="error-text">{vm.Error}</span>}
          <div className="spacer" />
          <Btn onClick={() => cmd(vm, "CancelCommand")}>{t("取消")}</Btn>
          <Btn kind="primary" onClick={() => cmd(vm, "SaveCommand")}>
            {t("保存")}
          </Btn>
        </>
      }
    >
      <div className="quote">
        <p>{vm.SourceLine}</p>
        {vm.TranslationLine && <p>{vm.TranslationLine}</p>}
        <small className="dim">{vm.StatusLine}</small>
      </div>
      <span className="labeled-head">{t("哪里有问题（可多选）")}</span>
      <div className="chips">
        {types.map((r) => (
          <TypeChip key={r.$} typeRef={r} />
        ))}
      </div>
      {field(t("正确的原话（听错时填）"), "ExpectedSource")}
      {field(t("正确的译文（翻错时填）"), "ExpectedTranslation")}
      {field(t("备注（可选）"), "Note")}
      {vm.CanFixTerm && (
        <Toggle checked={vm.TermOpen} onChange={(v: boolean) => set(vm, "TermOpen", v)} help={t("译法和误识别会记入“我的术语”，下一句起生效。")}>
          {t("改正并调整术语")}
        </Toggle>
      )}
      {vm.CanFixTerm && vm.TermOpen && (
        <div className="subpanel">
          <div className="grid two">
            {field(vm.TermWordLabel, "TermWord", { onBlur: () => cmd(vm, "LookupCommand") })}
            {field(vm.TermTargetLabel, "TermTarget")}
          </div>
          {field(t("识别时被听成了（可选）"), "TermMisheard")}
          {vm.CanKeep && (
            <Toggle checked={vm.TermKeep} onChange={(v: boolean) => set(vm, "TermKeep", v)}>
              {t("中文里保留英文原名")}
            </Toggle>
          )}
          <Toggle checked={vm.TermThisPack} onChange={(v: boolean) => set(vm, "TermThisPack", v)}>
            {vm.ThisPackText}
          </Toggle>
        </div>
      )}
    </Modal>
  );
}

function TypeChip({ typeRef }: { typeRef: Ref }) {
  const type = useVm(typeRef);
  if (!type) return null;
  return (
    <button type="button" role="checkbox" aria-checked={type.Checked} className={`chip-check ${type.Checked ? "on" : ""}`} onClick={() => set(type, "Checked", !type.Checked)}>
      {type.Label}
    </button>
  );
}

export function SpeakerDialog({ vm }: any) {
  const buttons = (list: any[]) => (
    <div className="chips">
      {(list ?? []).map((b, i) => (
        <Btn key={i} onClick={() => cmd(b, "Command")}>
          {b.Text}
        </Btn>
      ))}
    </div>
  );
  return (
    <Modal open={vm.IsOpen} onClose={() => cmd(vm, "CloseCommand")} title={vm.Title} className="narrow">
      <span className="labeled-head">{t("名字（只在这一局有效）")}</span>
      <div className="row">
        <Field className="grow" value={vm.Name} disabled={!vm.NameEnabled} onChange={(v: string) => set(vm, "Name", v)} onEnter={() => cmd(vm, "RenameCommand")} />
        <Btn kind="primary" disabled={!vm.NameEnabled} onClick={() => cmd(vm, "RenameCommand")}>
          {t("改名")}
        </Btn>
      </div>
      {vm.Editable && (
        <>
          {(vm.Moves ?? []).length > 0 && (
            <>
              <span className="labeled-head">{t("这句其实是")}</span>
              {buttons(vm.Moves)}
            </>
          )}
          {(vm.Merges ?? []).length > 0 && (
            <>
              <span className="labeled-head">{t("把这个队友合并到")}</span>
              {buttons(vm.Merges)}
            </>
          )}
        </>
      )}
      {vm.Note && <p className="dim">{vm.Note}</p>}
    </Modal>
  );
}
