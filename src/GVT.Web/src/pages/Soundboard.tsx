import { CircleDot, Music2, Play, Plus, RotateCcw, Square, Trash2 } from "lucide-react";
import { useDropzone } from "react-dropzone";
import { cmd, dropFiles, set, useRoot, useVm, type Obj, type Ref } from "../bridge.ts";
import { Btn, Labeled, PageTitle, Slider, Tip, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";

export default function SoundboardPage() {
  const vm = useRoot("soundboard");
  const sounds = useVm<Ref[]>(vm.Sounds) ?? [];
  const { getRootProps, getInputProps, isDragActive } = useDropzone({ noClick: true, noKeyboard: true, onDrop: (files) => files.length && dropFiles(files) });
  return (
    <div {...getRootProps({ className: `soundboard ${isDragActive ? "dragging" : ""}` })}>
      <input {...getInputProps()} />
      <PageTitle
        title={t("语音包")}
        help={t("点击即通过虚拟麦克风播给队友，未开始翻译也能用。\n支持 mp3、wav、m4a、aac、wma、flac，单个最长 2 分钟，可直接拖入本页。\n添加时会复制一份，删除原文件不受影响。")}
      >
        {vm.CanRestore && (
          <Tip text={t("把隐藏了的自带语音显示回来，改过的名字也恢复")}>
            <Btn kind="ghost" icon={<RotateCcw size={14} />} onClick={() => cmd(vm, "RestoreCommand")}>
              {vm.RestoreText}
            </Btn>
          </Tip>
        )}
        <Btn kind="primary" icon={<Plus size={14} />} onClick={() => cmd(vm, "AddCommand")}>
          {t("添加音频")}
        </Btn>
      </PageTitle>

      <section className="card sound-settings">
        <p>{t("点一下就放给队友听")}</p>
        <Labeled label={t("给队友的音量")} value={vm.VolumeText} className="grow">
          <Slider value={vm.Volume} min={0} max={1.5} step={0.05} onChange={(v: number) => set(vm, "Volume", v)} />
        </Labeled>
        <Toggle checked={vm.Monitor} onChange={(v: boolean) => set(vm, "Monitor", v)}>
          {t("自己耳机里也播一遍")}
        </Toggle>
        <div className="row">
          <span className="dim">{vm.WheelHint}</span>
          <Btn onClick={() => cmd(vm, "SetWheelKeyCommand")}>{vm.WheelKeyText}</Btn>
        </div>
      </section>

      {sounds.length === 0 ? (
        <div className="empty tall">
          <Music2 size={34} strokeWidth={1.3} />
          <p>{t("还没有语音")}</p>
          <small>{t("点“添加音频”，或者把音频文件拖到这里")}</small>
        </div>
      ) : (
        <div className="sounds">
          {sounds.map((s) => (
            <Sound key={s.$} itemRef={s} vm={vm} />
          ))}
        </div>
      )}
    </div>
  );
}

function Sound({ itemRef, vm }: { itemRef: Ref; vm: Obj }) {
  const s = useVm(itemRef);
  if (!s) return null;
  return (
    <div className={`sound ${s.IsPlaying ? "playing" : ""}`}>
      <Tip text={s.Tip}>
        <button type="button" className="sound-main" onClick={() => cmd(vm, "PlayCommand", s)}>
          <span className="sound-disc">{s.IsPlaying ? <Square size={13} fill="currentColor" /> : <Play size={14} fill="currentColor" />}</span>
          <span className="sound-text">
            <b>{s.Name}</b>
            <small>{s.DurationText}</small>
          </span>
        </button>
      </Tip>
      <div className="sound-actions">
        <Tip text={s.WheelTip}>
          <button type="button" className={`wheel-chip ${s.OnWheel ? "on" : ""}`} onClick={() => cmd(vm, "ToggleWheelCommand", s)}>
            <CircleDot size={11} />
            {s.WheelText}
          </button>
        </Tip>
        <Tip text={s.DeleteTip}>
          <button type="button" className="icon-btn" onClick={() => cmd(vm, "DeleteCommand", s)}>
            <Trash2 size={13} />
          </button>
        </Tip>
      </div>
    </div>
  );
}
