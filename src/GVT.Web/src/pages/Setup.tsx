import { AlertTriangle, AudioLines, Check, Download, ExternalLink, Mic, RefreshCw, X } from "lucide-react";
import { useRef, useState } from "react";
import { call, can, cmd, set, useRoot } from "../bridge.ts";
import { Btn, Card, Help, Labeled, PageTitle, Segmented, Select, Tip, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";
import { useUi } from "../ui.ts";

export default function SetupPage() {
  const vm = useRoot("setup");
  const [key, setKey] = useState("");
  const [flash, setFlash] = useState(false);
  const keyInput = useRef<HTMLInputElement>(null);
  const devices = useRef<HTMLDivElement>(null);
  const guide = useRef<HTMLDivElement>(null);

  useUi("apiKey", () => {
    keyInput.current?.focus();
    keyInput.current?.scrollIntoView({ block: "center" });
  });
  useUi("devices", () => {
    devices.current?.scrollIntoView({ block: "start" });
    setFlash(true);
    setTimeout(() => setFlash(false), 1000);
  });
  useUi("guide", () => guide.current?.scrollIntoView({ block: "start" }));

  const save = async () => {
    if (await call<boolean>("saveKey", key)) setKey("");
  };

  const device = (label: string, list: string, prop: string, help?: string) => (
    <Labeled label={label} help={help}>
      <Select className="wide" value={vm[prop]} options={(vm[list] ?? []).map((d: string) => ({ value: d, label: d }))} onChange={(v) => set(vm, prop, v)} />
    </Labeled>
  );
  const cable = (ok: boolean, text: string) => (
    <span className={`badge ${ok ? "ok" : "warn"}`}>
      {ok ? <Check size={13} /> : <X size={13} />}
      {text}
    </span>
  );
  const row = (label: string, help: string, control: any) => (
    <div className="setting">
      <div className="setting-label">
        <span>{label}</span>
        <Help text={help} />
      </div>
      {control}
    </div>
  );
  const seg = (prop: string, options: [any, string][]) => (
    <Segmented value={vm[prop]} options={options.map(([value, label]) => ({ value, label }))} onChange={(v) => set(vm, prop, v)} />
  );

  return (
    <>
      <PageTitle title={t("设备与接入")}>
        {vm.HasKey ? (
          <span className="badge ok">
            <Check size={13} />
            {vm.KeyStatusText}
          </span>
        ) : (
          <>
            <span className="badge warn">{vm.KeyStatusText}</span>
            <Tip text={t("打开阿里云百炼控制台的 API Key 页面")}>
              <Btn kind="primary" onClick={() => cmd(vm, "CreateKeyCommand")}>
                {t("去创建 API Key")}
                <ExternalLink size={13} />
              </Btn>
            </Tip>
          </>
        )}
      </PageTitle>

      <Card title={t("阿里云百炼 API Key")} help={t("请使用按量付费的 Key（sk-ws- 开头），不支持 sk-sp- 开头的套餐 Key。\nKey 加密保存在本机。")}>
        <div className="row">
          <input ref={keyInput} type="password" className="field grow" value={key} onChange={(e) => setKey(e.target.value)} onKeyDown={(e) => e.key === "Enter" && save()} autoComplete="off" />
          <Btn kind="primary" onClick={save}>
            {t("保存")}
          </Btn>
        </div>
      </Card>

      <div ref={devices} className={flash ? "flash" : ""}>
        <Card
          title={t("音频设备")}
          tools={
            <>
              <Tip text={t("一步步试麦克风、译音发送和队友声音")}>
                <Btn icon={<Mic size={14} />} onClick={() => cmd(vm, "SoundCheckCommand")}>
                  {t("试音")}
                </Btn>
              </Tip>
              {vm.ShowRefresh && (
                <Btn icon={<RefreshCw size={14} />} onClick={() => cmd(vm, "RefreshDevicesCommand")}>
                  {t("重新检测")}
                </Btn>
              )}
              {vm.ShowInstall && (
                <Btn kind="primary" icon={<Download size={14} />} disabled={!vm.CanInstall || !can(vm.InstallEnvCommand)} onClick={() => cmd(vm, "InstallEnvCommand")}>
                  {vm.InstallText}
                </Btn>
              )}
            </>
          }
        >
          <div className="row wrap">
            {cable(vm.CableAOk, vm.CableAText)}
            {cable(vm.CableBOk, vm.CableBText)}
          </div>
          {vm.EnvMissing && (
            <div className="warning inline">
              <AlertTriangle size={15} />
              <span>{vm.EnvMissingText}</span>
            </div>
          )}
          <div className="grid two">
            {device(t("我的麦克风"), "MicList", "Mic")}
            {device(t("译音发送到"), "SendOutList", "SendOut", t("选择 CABLE Input；游戏或语音软件的麦克风选 CABLE Output。"))}
            {device(t("队友声音来源"), "SourceList", "Source", t("选 Hi-Fi Cable Output。游戏的“语音聊天输出设备”要选它的另一端 Hi-Fi Cable Input。"))}
            {device(t("我的耳机"), "HeadphoneList", "Headphone")}
          </div>
        </Card>
      </div>

      <div ref={guide}>
        <Card title={t("在游戏 / 语音软件里这样设置")} tools={seg("Guide", [["MW4", "MW4"], ["KOOK", "KOOK"], ["Discord", "Discord"]])}>
          <div className="steps">
            {(vm.GuideSteps ?? []).map((s: any, i: number) => (
              <div className="step" key={i}>
                <i>
                  <AudioLines size={13} />
                </i>
                <span>{s.Where}</span>
                <b>{s.Value}</b>
              </div>
            ))}
          </div>
        </Card>
      </div>

      <div className="grid two top">
        <Card title={t("说话与发送")}>
          <div className="setting">
            <div className="setting-label">
              <span>{t("说话方式")}</span>
            </div>
            {seg("Gate", [["PushToTalk", t("按住说话（推荐）")], ["VoiceActivity", t("语音激活")]])}
          </div>
          <Toggle
            checked={vm.StreamWhileHolding}
            disabled={!vm.StreamEnabled}
            onChange={(v: boolean) => set(vm, "StreamWhileHolding", v)}
            help={t("按住时每说完一句就先发给队友，长话不必等松键。\n已发出的部分无法撤回，衔接可能略差。\n需使用“按住说话”和 Fun-ASR，下次开始翻译时生效。")}
          >
            {vm.StreamText}
          </Toggle>
          <Toggle checked={vm.DoubleTapCancel} onChange={(v: boolean) => set(vm, "DoubleTapCancel", v)} help={t("松开按键后快速双击，取消还没发出的这句。队友已听到的部分无法撤回，建议搭配“发出前等一下”。立即生效。")}>
            {t("松开后双击按住说话键：取消刚说的那句")}
          </Toggle>
          {row(t("发出前等一下"), t("发送前稍等片刻，方便查看文字并取消，浮窗显示倒计时。\n等待越久，队友听到越晚。下次开始翻译时生效。"),
            seg("HoldMs", [[0, t("不等")], [300, t("0.3 秒")], [500, t("0.5 秒（推荐）")], [1000, t("1 秒")], [1500, t("1.5 秒")]]))}
        </Card>

        <Card title={t("识别与翻译")}>
          {row(t("翻译风格"), t("决定译文的速度和口语程度。\n快：最快、最便宜，偶尔译错意思。\n均衡：居中。\n自然：最像真人说话，稍慢、稍贵。\n下次开始翻译时生效。"),
            seg("Speed", [["Fast", t("快")], ["Balanced", t("均衡")], ["Natural", t("自然（推荐）")]]))}
          {row(t("识别队友的话"), t("Qwen3-ASR：对口音和游戏语音更准，能自动判断队友每句话的语种。\nFun-ASR：旧版识别。\n下次开始翻译时生效。"),
            seg("RecvQwen3", [[true, t("Qwen3-ASR（推荐）")], [false, "Fun-ASR"]]))}
          {row(t("识别我说的话"), t("Fun-ASR：支持游戏热词，实测中文更稳定。\nQwen3-ASR：口头停顿更少，偶尔会把意思听反。\n下次开始翻译时生效。"),
            seg("SendQwen3", [[false, t("Fun-ASR（推荐）")], [true, "Qwen3-ASR"]]))}
          <Toggle checked={vm.SpeakerId} onChange={(v: boolean) => set(vm, "SpeakerId", v)} help={t("在本机按声音区分队友 A / B / C，并在对话和浮窗中标注。声纹不上传、不保存。\n识别有误时，点对话里的名字即可改正。下次开始翻译时生效。")}>
            {t("区分不同队友（试验）")}
          </Toggle>
        </Card>
      </div>
    </>
  );
}
