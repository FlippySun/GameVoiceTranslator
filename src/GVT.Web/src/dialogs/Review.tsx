// 赛后复盘：逐句重听，判对错，反复听错的词可以直接加进术语。
import { Play, Square } from "lucide-react";
import { cmd, set, useRoot, useVm, type Obj, type Ref } from "../bridge.ts";
import { Btn, Field, Modal, Segmented, Tip, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";
import { useUi } from "../ui.ts";

export function ReviewDialog() {
  const vm = useRoot("review");
  const items = useVm<Ref[]>(vm.Items) ?? [];
  const words = useVm<Ref[]>(vm.Words) ?? [];
  useUi("reviewFocus", (id) => document.getElementById(`review-${id}`)?.scrollIntoView({ block: "nearest", behavior: "smooth" }));
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CloseCommand")}
      onEscape={(e: KeyboardEvent) => {
        // 正在改正某句时，Esc 只是不改了（输入框自己处理）
        if ((e.target as HTMLElement)?.closest?.(".review-edit")) e.preventDefault();
      }}
      title={vm.Title}
      sub={vm.Subtitle}
      className="wide-dialog"
      footer={
        <>
          {vm.IsListening && (
            <>
              <Toggle checked={vm.AutoNext} onChange={(v: boolean) => set(vm, "AutoNext", v)}>
                {t("判完自动放下一句")}
              </Toggle>
              <span className="dim">{vm.CountText}</span>
            </>
          )}
          {vm.Error && <span className="error-text">{vm.Error}</span>}
          <div className="spacer" />
          {vm.IsWorking && (
            <>
              <Btn onClick={() => cmd(vm, "CancelCommand")}>{t("取消")}</Btn>
              <Btn onClick={() => cmd(vm, "StopEarlyCommand")}>{t("先看已经听完的")}</Btn>
            </>
          )}
          {vm.ShowStart && (
            <Btn kind="primary" onClick={() => cmd(vm, "StartCommand")}>
              {t("开始复盘")}
            </Btn>
          )}
          {vm.IsListening && (
            <Btn kind="primary" onClick={() => cmd(vm, "CloseCommand")}>
              {t("完成")}
            </Btn>
          )}
        </>
      }
    >
      {vm.IsIntro && (
        <>
          {vm.ShowSampleSizes && (
            <Segmented
              value={vm.IsSample60 ? "60" : "20"}
              options={[
                { value: "20", label: t("抽 20 句") },
                { value: "60", label: t("抽 60 句") },
              ]}
              onChange={(v) => cmd(vm, "SampleSizeCommand", v)}
            />
          )}
          <p className="pre">{vm.Message}</p>
          {vm.RecordingOff && <Btn onClick={() => cmd(vm, "EnableRecordingCommand")}>{t("打开“保存识别音频”")}</Btn>}
        </>
      )}
      {vm.IsWorking && (
        <>
          <p>{vm.ProgressText}</p>
          <div className="level">
            <i style={{ width: `${(vm.Progress ?? 0) * 100}%` }} />
          </div>
        </>
      )}
      {vm.IsListening && (
        <>
          <p className="pre">{vm.Message}</p>
          <div className="review-list">
            {items.map((r) => (
              <Item key={r.$} itemRef={r} vm={vm} />
            ))}
          </div>
          {vm.HasWords && (
            <div className="review-words">
              <h4>{t("反复听错的词")}</h4>
              <p className="dim">{t("加进术语后，翻译时会按它处理。")}</p>
              {words.map((r) => (
                <Word key={r.$} wordRef={r} vm={vm} />
              ))}
            </div>
          )}
        </>
      )}
    </Modal>
  );
}

function Item({ itemRef, vm }: { itemRef: Ref; vm: Obj }) {
  const item = useVm(itemRef);
  const player = useVm(item?.Player);
  if (!item) return null;
  const judge = (label: string, tip: string, command: string, on: boolean) => (
    <Tip text={tip}>
      <Btn className={on ? "on" : ""} aria-pressed={on} onClick={() => cmd(vm, command, item)}>
        {label}
      </Btn>
    </Tip>
  );
  return (
    <div className={`review-item ${item.IsMe ? "me" : "mate"} ${item.Judged ? "judged" : ""}`} id={`review-${item.__id}`}>
      <Tip text={t("在耳机里重听当时的原声录音")}>
        <button type="button" className={`play ${player?.IsPlaying ? "on" : ""}`} onClick={() => cmd(vm, "PlayCommand", item)}>
          {player?.IsPlaying ? <Square size={12} fill="currentColor" /> : <Play size={13} fill="currentColor" />}
        </button>
      </Tip>
      <div className="review-body">
        <div className="meta">
          <b className="who">{item.Who}</b>
          <span className="time">{item.TimeText}</span>
          <span className="faint">{item.MarkedText}</span>
          <span className="state">{item.StateText}</span>
        </div>
        <p>
          <small>{t("当时识别成")}</small>
          {item.Recognized}
        </p>
        {item.ShowOffline && (
          <p>
            <small>{t("重听识别成")}</small>
            {item.Offline}
          </p>
        )}
        {item.HasTranslation && <p className="dim">{item.Translation}</p>}
        <div className="row">
          {judge(t("对"), t("当时识别的就是说的话"), "RightCommand", item.IsRight)}
          {judge(t("错"), t("当时识别错了，填一下实际说的是什么"), "WrongCommand", item.IsWrong)}
          {judge(t("听不清"), t("连人也听不清在说什么"), "UnclearCommand", item.IsUnclear)}
        </div>
        {item.Editing && (
          <div
            className="row review-edit"
            onKeyDown={(e) => {
              if (e.key === "Escape") set(item, "Editing", false);
            }}
          >
            <Tip text={t("实际说的话")}>
              <input
                className="field grow"
                autoFocus
                defaultValue={item.EditText}
                onChange={(e) => set(item, "EditText", e.target.value)}
                onKeyDown={(e) => {
                  if (e.key === "Enter" && !e.nativeEvent.isComposing) cmd(vm, "SaveWrongCommand", item);
                }}
              />
            </Tip>
            <Btn kind="primary" onClick={() => cmd(vm, "SaveWrongCommand", item)}>
              {t("保存")}
            </Btn>
          </div>
        )}
      </div>
    </div>
  );
}

function Word({ wordRef, vm }: { wordRef: Ref; vm: Obj }) {
  const w = useVm(wordRef);
  if (!w) return null;
  return (
    <div className="review-word">
      <div className="row">
        <b>{w.Word}</b>
        <span className="dim">{w.CountText}</span>
      </div>
      <div className="grid two">
        <label className="labeled">
          <span className="labeled-head">{w.TargetLabel}</span>
          <Field value={w.Target} onChange={(v: string) => set(w, "Target", v)} />
        </label>
        <label className="labeled">
          <span className="labeled-head">{t("常被听成（可以清空）")}</span>
          <Field value={w.Heard} onChange={(v: string) => set(w, "Heard", v)} />
        </label>
      </div>
      <div className="row end">
        {w.IsDone ? <span className="badge ok">{w.Done}</span> : <Btn onClick={() => cmd(vm, "AddWordCommand", w)}>{t("加进术语")}</Btn>}
      </div>
    </div>
  );
}
