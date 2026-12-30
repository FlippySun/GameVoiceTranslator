import { Check, Mic, Play, Sparkles } from "lucide-react";
import { useRef } from "react";
import { can, cmd, set, useRoot, useVm, type Obj, type Ref } from "../bridge.ts";
import { Btn, Card, Field, Help, Labeled, PageTitle, Segmented, Select, Slider, Tip, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";
import { useUi } from "../ui.ts";

export default function VoicePage() {
  const vm = useRoot("voice");
  const top = useRef<HTMLDivElement>(null);
  const clone = useRef<HTMLDivElement>(null);
  useUi("scroll", (to) => {
    const scroller = top.current?.closest(".page");
    if (to === "clone") clone.current?.scrollIntoView({ block: "start" });
    else scroller?.scrollTo({ top: to === "bottom" ? scroller.scrollHeight : 0 });
  });
  const receive = !!vm.ShowReceive;
  return (
    <>
      <div ref={top} />
      <PageTitle title={t("声音")} help={t("点 ▶ 在耳机中试听。修改从下一句起生效。")}>
        <Segmented
          value={receive}
          options={[
            { value: false, label: vm.SendTabText },
            { value: true, label: vm.RecvTabText },
          ]}
          onChange={(v) => set(vm, "ShowReceive", v)}
        />
      </PageTitle>
      {!receive ? (
        <>
          {vm.SendsOriginal && <div className="warning inline">{t("现在发给队友的是你的原声（不翻译），下面的声音暂时用不上。")}</div>}
          <Card title={t("音色")} help={t("旧版 Qwen3 音色不支持说话风格和语速调节。")}>
            <Voices vm={vm} voices={vm.SendVoices} selected={vm.SendVoice} prop="SendVoice" side="me" />
          </Card>
          <div ref={clone}>
            <CloneCard cloneRef={vm.Clone} />
          </div>
          <Card title={t("语气与语速")}>
            <Labeled label={t("说话风格")}>
              <Styles vm={vm} prop="SendStyle" />
            </Labeled>
            <Labeled label={t("语速")} value={vm.SendRateText}>
              <Slider value={vm.SendRate} min={0.8} max={1.5} step={0.05} onChange={(v: number) => set(vm, "SendRate", v)} />
            </Labeled>
            <Toggle checked={vm.UrgentTone} onChange={(v: boolean) => set(vm, "UrgentTone", v)} help={t("你喊得又响又急时，译音也读得更快、更响。音色不变，不另收费。旧版 Qwen3 音色不支持。")}>
              {t("我喊得急，译音也读得急一点")}
            </Toggle>
            <Toggle checked={vm.Emotion} onChange={(v: boolean) => set(vm, "Emotion", v)} help={t("按你说的话和音量判断激动、生气、慌张、喊叫等情绪，让队友听到的声音也带上；平静的话不变。听不出只靠语气表达的讽刺或低落。只支持 qwen-audio 系列音色（含个人音色）。")}>
              {t("译音带上我的情绪")}
            </Toggle>
            <Labeled label={t("自定义风格")} help={t("可选。用英文描述语气，如 Speak like a calm squad leader。填写后覆盖说话风格。")}>
              <Field lazy value={vm.SendInstruction} onChange={(v: string) => set(vm, "SendInstruction", v)} />
            </Labeled>
          </Card>
          {vm.CanDesign && (
            <Card title={vm.DesignTitle} help={t("描述性别、年龄、口音和语气（只支持中文或英文），例如“二十出头的美国男生，嗓音略沙哑，语速偏快”。约 10 秒生成。")}>
              <div className="row">
                <Field className="grow" value={vm.DesignPrompt} onChange={(v: string) => set(vm, "DesignPrompt", v)} />
                <Btn kind="primary" icon={<Sparkles size={14} />} disabled={!can(vm.DesignCommand)} onClick={() => cmd(vm, "DesignCommand")}>
                  {vm.DesignButtonText}
                </Btn>
              </div>
            </Card>
          )}
        </>
      ) : (
        <>
          <Card title={t("音色")}>
            <Voices vm={vm} voices={vm.RecvVoices} selected={vm.RecvVoice} prop="RecvVoice" side="mate" />
          </Card>
          <Card title={t("播报")}>
            <Labeled label={t("说话风格")}>
              <Styles vm={vm} prop="RecvStyle" />
            </Labeled>
            <Labeled label={t("语速")} value={vm.RecvRateText}>
              <Slider value={vm.RecvRate} min={0.8} max={1.6} step={0.05} onChange={(v: number) => set(vm, "RecvRate", v)} />
            </Labeled>
            <Toggle checked={vm.CatchUp} onChange={(v: boolean) => set(vm, "CatchUp", v)} help={t("播报积压时自动读快一些，追上后恢复。旧版 Qwen3 音色不支持。立即生效。")}>
              {t("积压时读快一点")}
            </Toggle>
            <Toggle checked={vm.AskedAlert} onChange={(v: boolean) => set(vm, "AskedAlert", v)} help={t("队友叫你或向你求助时，播报前响提示音并高亮该句。偶尔会漏判或误判。立即生效。")}>
              {t("找你的话提醒")}
            </Toggle>
            <Toggle checked={vm.PerSpeaker} onChange={(v: boolean) => set(vm, "PerSpeaker", v)} help={t("给每位队友分配不同的音色，听声即可分辨。\n需先在“设备与接入”开启“区分不同队友”。")}>
              {t("不同队友用不同的音色")}
            </Toggle>
            <div className={`grid auto ${vm.PerSpeaker ? "" : "disabled"}`}>
              {(vm.Speakers ?? []).map((r: Ref) => (
                <Speaker key={r.$} slotRef={r} />
              ))}
            </div>
          </Card>
        </>
      )}
    </>
  );
}

function Styles({ vm, prop }: { vm: Obj; prop: string }) {
  return (
    <Segmented
      value={vm[prop]}
      options={[
        { value: "Casual", label: t("开黑口语") },
        { value: "Callout", label: t("冷静报点") },
        { value: "Standard", label: t("标准") },
      ]}
      onChange={(v) => set(vm, prop, v)}
    />
  );
}

function Voices({ vm, voices, selected, prop, side }: any) {
  return (
    <div className={`voices ${side}`}>
      {(voices ?? []).map((v: any) => {
        const on = selected && v.Id === selected.Id;
        return (
          <div key={v.Id} className={`voice ${on ? "on" : ""}`}>
            <button type="button" className="voice-main" aria-pressed={on} onClick={() => set(vm, prop, v)}>
              <b>{v.DisplayName}</b>
              <small>{v.DisplayDescription}</small>
              {on && <Check size={15} className="mark" />}
            </button>
            <Tip text={t("在耳机里试听")}>
              <button type="button" className="icon-btn" onClick={() => cmd(vm, "PreviewCommand", v)}>
                <Play size={13} fill="currentColor" />
              </button>
            </Tip>
          </div>
        );
      })}
    </div>
  );
}

function Speaker({ slotRef }: { slotRef: Ref }) {
  const slot = useVm(slotRef);
  if (!slot) return null;
  return (
    <Labeled label={<span style={{ color: slot.Color }}>{slot.Label}</span>}>
      <Select className="wide" value={slot.Selected?.Id} options={(slot.Choices ?? []).map((c: any) => ({ value: c.Id, label: c.Name }))} onChange={(id) => set(slot, "Selected", slot.Choices.find((c: any) => c.Id === id))} />
    </Labeled>
  );
}

function CloneCard({ cloneRef }: { cloneRef: Ref }) {
  const vm = useVm(cloneRef);
  if (!vm) return null;
  return (
    <Card
      className="clone"
      title={
        <>
          {t("个人音色")}
          <span className="badge">{t("试验")}</span>
        </>
      }
      help={t("录约 30 秒，生成一个像你本人的音色。生成免费，朗读按用量计费。\n说话风格对个人音色不生效。")}
    >
      {vm.IsIntro && (
        <>
          <p className="pre">{vm.IntroText}</p>
          <Toggle checked={vm.Consent} onChange={(v: boolean) => set(vm, "Consent", v)}>
            {t("这是我本人的声音，我同意上传用于生成音色")}
          </Toggle>
          <div className="row end">
            {vm.CanBack && <Btn onClick={() => cmd(vm, "BackCommand")}>{t("返回")}</Btn>}
            <Btn kind="primary" icon={<Mic size={14} />} disabled={!can(vm.StartRecordingCommand)} onClick={() => cmd(vm, "StartRecordingCommand")}>
              {t("开始录音")}
            </Btn>
          </div>
        </>
      )}
      {vm.IsRecording && (
        <>
          <p className="dim">
            {vm.CardNumberText} · {vm.RecordingTip}
          </p>
          <p className="card-text">{vm.CardText}</p>
          {vm.CardWarning && <div className="warning inline">{vm.CardWarning}</div>}
          <div className="row">
            <i className="rec-dot" />
            <span>{vm.RecordText}</span>
            <div className="level grow">
              <i style={{ width: `${Math.round(Math.max(0, Math.min(1, vm.Level)) * 100)}%` }} />
            </div>
          </div>
          <div className="row end">
            <Btn onClick={() => cmd(vm, "CancelRecordingCommand")}>{t("取消")}</Btn>
            {vm.CanRedoPrevious && <Btn onClick={() => cmd(vm, "RedoPreviousCommand")}>{t("重录上一段")}</Btn>}
            <Btn kind="primary" onClick={() => cmd(vm, "NextCardCommand")}>
              {vm.NextText}
            </Btn>
          </div>
        </>
      )}
      {vm.IsReview && (
        <>
          <p className="pre">{vm.ReportText}</p>
          {vm.ProblemsText && <div className="warning inline pre">{vm.ProblemsText}</div>}
          {vm.SampleOk && <span className="badge ok">{t("录音没问题，可以生成了。")}</span>}
          <Toggle checked={vm.PreferSimilar} onChange={(v: boolean) => set(vm, "PreferSimilar", v)} help={t("开启后更像你本人，每句约慢 0.2 秒，价格略高。关闭后更快、更省。")}>
            {t("高音质模型")}
          </Toggle>
          <div className="row end">
            <Btn onClick={() => cmd(vm, "RerecordCommand")}>{t("重录")}</Btn>
            <Btn kind="primary" disabled={!vm.SampleOk || !can(vm.CreateCommand)} onClick={() => cmd(vm, "CreateCommand")}>
              {t("生成个人音色（免费）")}
            </Btn>
          </div>
        </>
      )}
      {vm.IsCreating && (
        <div className="row">
          <span className="grow">{vm.StatusText}</span>
          <Btn onClick={() => cmd(vm, "CancelCreateCommand")}>{t("取消")}</Btn>
        </div>
      )}
      {vm.IsDone && (
        <>
          <p>{vm.UseHint}</p>
          <div className="voices me">
            {(vm.Options ?? []).map((o: any, i: number) => (
              <div key={i} className={`voice ${o.IsSelected ? "on" : ""}`}>
                <button type="button" className="voice-main" aria-pressed={o.IsSelected} onClick={() => cmd(vm, "SelectCommand", o)}>
                  <b>{o.Name}</b>
                  <small>{o.Description}</small>
                  {o.IsSelected && <Check size={15} className="mark" />}
                </button>
                <Tip text={t("在耳机里试听")}>
                  <button type="button" className="icon-btn" onClick={() => cmd(vm, "PreviewVersionCommand", o)}>
                    <Play size={13} fill="currentColor" />
                  </button>
                </Tip>
              </div>
            ))}
          </div>
          {vm.MineHint && <p className="dim">{vm.MineHint}</p>}
          <div className="row end wrap">
            <Btn onClick={() => cmd(vm, "RecordAgainCommand")}>{vm.RecordAgainText}</Btn>
            <Btn onClick={() => cmd(vm, "CompareSystemCommand")}>{t("与 Ryan 对比")}</Btn>
            <Btn kind={vm.ConfirmingDelete ? "danger" : "ghost"} onClick={() => cmd(vm, "DeleteCommand")}>
              {vm.DeleteText}
            </Btn>
          </div>
        </>
      )}
    </Card>
  );
}
