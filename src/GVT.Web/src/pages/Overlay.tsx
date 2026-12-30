import { Lock, Move, RotateCcw } from "lucide-react";
import { cmd, set, useRoot, useVm, type Obj, type Ref } from "../bridge.ts";
import { Btn, Card, Help, Labeled, PageTitle, Slider, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";

export default function OverlayPage() {
  const vm = useRoot("overlay");
  const rows = useVm<Ref[]>(vm.Rows) ?? [];
  const slider = (label: any, text: string, prop: string, min: number, max: number, step: number) => (
    <Labeled label={label} value={text}>
      <Slider value={vm[prop]} min={min} max={max} step={step} onChange={(v: number) => set(vm, prop, v)} />
    </Labeled>
  );
  return (
    <>
      <PageTitle title={t("浮窗与快捷键")}>
        <Btn kind="ghost" icon={<RotateCcw size={14} />} onClick={() => cmd(vm, "ResetCommand")}>
          {t("恢复默认")}
        </Btn>
      </PageTitle>
      <div className="grid two top">
        <Card title={t("游戏内浮窗")} help={t("浮窗不抢焦点、鼠标可穿透，请将游戏设为“无边框全屏”。\n编辑时可拖动、缩放，并调整背景、字号和颜色。")}>
          <Toggle checked={vm.Visible} onChange={(v: boolean) => set(vm, "Visible", v)}>
            {t("游戏内浮窗")}
          </Toggle>
          <div className="row">
            <Btn kind="primary" icon={vm.Editing ? <Lock size={14} /> : <Move size={14} />} onClick={() => cmd(vm, "ToggleEditCommand")}>
              {vm.EditButtonText}
            </Btn>
            <span className="dim">{vm.EditHint}</span>
          </div>
          {slider(t("字号"), vm.FontText, "FontSize", 12, 34, 1)}
          {slider(t("背景不透明度"), vm.OpacityText, "Opacity", 0.2, 1, 0.05)}
          {slider(<span title={t("拖到最右边 = 一直保留")}>{t("字幕停留多久后淡出")}</span>, vm.HoldText, "Hold", 5, 125, 5)}
          <Toggle checked={vm.ShowOriginal} onChange={(v: boolean) => set(vm, "ShowOriginal", v)}>
            {t("译文下方显示原文")}
          </Toggle>
          <Toggle
            checked={vm.DraftSubtitles}
            onChange={(v: boolean) => set(vm, "DraftSubtitles", v)}
            help={t("队友一句话说了约 1 秒后，不等说完就先出译文：淡色部分可能还会变，说完后换成正式译文。语音播报不受影响；每句会多花一点翻译费用。")}
          >
            {t("队友长句边听边出译文")}
          </Toggle>
        </Card>
        <Card title={t("快捷键")} help={t("点击按键后按下新键，支持鼠标侧键。")}>
          {rows.map((r) => (
            <Hotkey key={r.$} rowRef={r} vm={vm} />
          ))}
        </Card>
      </div>
    </>
  );
}

function Hotkey({ rowRef, vm }: { rowRef: Ref; vm: Obj }) {
  const row = useVm(rowRef);
  if (!row) return null;
  return (
    <div className="setting hotkey">
      <div className="setting-label">
        <span>{row.Title}</span>
        <Help text={row.Description} />
      </div>
      <button
        type="button"
        className="key"
        onClick={(e) => {
          // 不留焦点：接着按的键是要设成快捷键的，不是来点这个按钮的
          e.currentTarget.blur();
          cmd(vm, "RebindCommand", row);
        }}
      >
        {row.Display}
      </button>
    </div>
  );
}
