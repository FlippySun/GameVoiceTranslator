// 术语页的弹窗：编辑术语、我和队友、社区术语包、帮助改进内置术语包。
import { Plus, RefreshCw, Trash2 } from "lucide-react";
import { useRef } from "react";
import { can, cmd, set, useRoot, useVm, type Obj, type Ref } from "../bridge.ts";
import { Btn, Field, Help, Modal, Select, Tip, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";
import { useUi } from "../ui.ts";

export function TermEditor() {
  const vm = useRoot("terms");
  const zh = useRef<HTMLInputElement>(null);
  const en = useRef<HTMLInputElement>(null);
  useUi("termFocus", (enFirst) => (enFirst ? en : zh).current?.focus());
  const categories = vm.EditorCategories ?? [];
  const field = (label: string, prop: string, help?: string, inputRef?: any) => (
    <label className="labeled">
      <span className="labeled-head">
        <span>{label}</span>
        {help && <Help text={help} />}
      </span>
      <Field inputRef={inputRef} value={vm[prop]} onChange={(v: string) => set(vm, prop, v)} onEnter={() => cmd(vm, "SaveTermCommand")} />
    </label>
  );
  const toggle = (prop: string, label: string, help?: string) => (
    <Toggle checked={vm[prop]} onChange={(v: boolean) => set(vm, prop, v)} help={help}>
      {label}
    </Toggle>
  );
  const aliasTip = t("俗称、简称，用逗号分开，和上面的说法一样处理。");
  return (
    <Modal
      open={vm.EditorOpen}
      onClose={() => cmd(vm, "CancelEditCommand")}
      title={vm.EditorTitle}
      className="wide-dialog"
      footer={
        <>
          {vm.EditorError && <span className="error-text">{vm.EditorError}</span>}
          <div className="spacer" />
          <Btn onClick={() => cmd(vm, "CancelEditCommand")}>{t("取消")}</Btn>
          <Btn kind="primary" onClick={() => cmd(vm, "SaveTermCommand")}>
            {t("保存")}
          </Btn>
        </>
      }
    >
      <div className="grid two">
        {field(t("中文说法"), "EdZh", undefined, zh)}
        {field(t("英文说法"), "EdEn", undefined, en)}
        {field(t("其他中文说法"), "EdZhAliases", aliasTip)}
        {field(t("其他英文说法"), "EdEnAliases", t("队友可能说的其他叫法，用逗号分开，和上面的说法一样处理。"))}
        {field(t("常被听成"), "EdMisheard", t("常见的误识别写法，用逗号分隔，仅用于纠正翻译。"))}
        <label className="labeled">
          <span className="labeled-head">{t("分类")}</span>
          <Select
            className="wide"
            value={vm.EdCategory?.Key}
            options={categories.map((c: any) => ({ value: c.Key, label: c.Name }))}
            onChange={(key) => set(vm, "EdCategory", categories.find((c: any) => c.Key === key))}
          />
        </label>
      </div>
      {toggle("EdShowOthers", t("日语、韩语、俄语叫法"))}
      {vm.EdShowOthers && (
        <div className="grid two">
          {field(t("俄语说法"), "EdRu")}
          {field(t("其他俄语说法"), "EdRuAliases")}
          {field(t("日语说法"), "EdJa")}
          {field(t("其他日语说法"), "EdJaAliases")}
          {field(t("韩语说法"), "EdKo")}
          {field(t("其他韩语说法"), "EdKoAliases")}
        </div>
      )}
      {toggle("EdKeep", t("中文里保留英文原名"), t("适用于枪名、型号等专名：翻成中文时保留英文原名；日语、韩语、俄语没填叫法时也用英文。"))}
      {toggle("EdHotword", t("用来帮助识别"), t("识别时优先匹配此写法。常见普通词建议关闭，避免误改。"))}
      {toggle("EdThisPack", vm.EditorThisPackText)}
    </Modal>
  );
}

export function PlayersDialog({ vm }: any) {
  const mates = useVm<Ref[]>(vm.Mates) ?? [];
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CloseCommand")}
      title={t("我和队友")}
      sub={t("游戏 ID 在译文中保持原样，名字只保存在本机。简称可填多个，用逗号分隔。")}
      className="wide-dialog"
      footer={
        <>
          {vm.Error && <span className="error-text">{vm.Error}</span>}
          <div className="spacer" />
          <Btn onClick={() => cmd(vm, "CloseCommand")}>{t("取消")}</Btn>
          <Btn kind="primary" onClick={() => cmd(vm, "SaveCommand")}>
            {t("保存")}
          </Btn>
        </>
      }
    >
      <div className="player-grid player-head">
        <span>{t("游戏 ID")}</span>
        <span>{vm.NamesHeader}</span>
        <span>{t("简称")}</span>
      </div>
      <span className="labeled-head">{t("我自己（队友叫到时提醒）")}</span>
      {vm.Me && <Player rowRef={vm.Me} />}
      <span className="labeled-head">{t("常一起玩的队友")}</span>
      {mates.map((r) => (
        <Player key={r.$} rowRef={r} vm={vm} />
      ))}
      <Btn kind="ghost" icon={<Plus size={14} />} onClick={() => cmd(vm, "AddCommand")}>
        {t("添加队友")}
      </Btn>
    </Modal>
  );
}

function Player({ rowRef, vm }: { rowRef: Ref; vm?: Obj }) {
  const row = useVm(rowRef);
  if (!row) return null;
  const field = (prop: string) => <Field value={row[prop]} onChange={(v: string) => set(row, prop, v)} />;
  return (
    <div className="player-grid">
      {field("Id")}
      {field("ZhNames")}
      {field("Aliases")}
      {vm && (
        <Tip text={t("删掉这个人")}>
          <button type="button" className="icon-btn" onClick={() => cmd(vm, "RemoveCommand", row)}>
            <Trash2 size={14} />
          </button>
        </Tip>
      )}
    </div>
  );
}

export function CommunityDialog({ vm }: any) {
  const items = useVm<Ref[]>(vm.Items) ?? [];
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CloseCommand")}
      title={t("社区术语包")}
      sub={t("玩家分享的术语包，下载后可在“游戏”列表中选择。")}
      className="wide-dialog"
      footer={
        <>
          <Tip text={t("在 GitHub 上看怎么投稿自己的术语包")}>
            <Btn kind="ghost" onClick={() => cmd(vm, "ContributeCommand")}>
              {t("我也要分享")}
            </Btn>
          </Tip>
          <div className="spacer" />
          <Btn icon={<RefreshCw size={14} />} onClick={() => cmd(vm, "ReloadCommand")}>
            {t("刷新")}
          </Btn>
          <Btn onClick={() => cmd(vm, "CloseCommand")}>{t("关闭")}</Btn>
        </>
      }
    >
      <Field value={vm.Filter} onChange={(v: string) => set(vm, "Filter", v)} placeholder={t("搜索游戏、名称或作者")} />
      {vm.LoadingIndex && <p className="dim">{t("正在读取索引…")}</p>}
      {vm.Error && <p className="error-text">{vm.Error}</p>}
      {vm.Empty && <p className="dim">{t("还没有社区术语包，欢迎第一个分享")}</p>}
      {items.map((r) => (
        <CommunityItem key={r.$} itemRef={r} vm={vm} />
      ))}
    </Modal>
  );
}

function CommunityItem({ itemRef, vm }: { itemRef: Ref; vm: Obj }) {
  const item = useVm(itemRef);
  if (!item) return null;
  return (
    <div className="list-item">
      <div className="grow">
        <b>{item.Name}</b>
        <small className="faint">{item.Meta}</small>
        <p className="dim">{item.Description}</p>
      </div>
      <Btn kind="primary" disabled={!item.CanInstall} onClick={() => cmd(vm, "InstallCommand", item)}>
        {item.ActionText}
      </Btn>
    </div>
  );
}

export function SuggestionsDialog({ vm }: any) {
  const items = useVm<Ref[]>(vm.Items) ?? [];
  return (
    <Modal
      open={vm.IsOpen}
      onClose={() => cmd(vm, "CloseCommand")}
      title={t("帮助改进内置术语包")}
      sub={t("以下是你与内置术语不同的词条，勾选后可提交给开发者。")}
      className="wide-dialog"
      footer={
        <>
          <div className="spacer" />
          <Btn onClick={() => cmd(vm, "CloseCommand")}>{t("取消")}</Btn>
          <Btn disabled={!can(vm.SaveFileCommand)} onClick={() => cmd(vm, "SaveFileCommand")}>
            {t("保存为文件…")}
          </Btn>
          <Btn kind="primary" disabled={!can(vm.SubmitCommand)} onClick={() => cmd(vm, "SubmitCommand")}>
            {t("在 GitHub 上提交")}
          </Btn>
        </>
      }
    >
      {vm.Empty && <p className="dim">{t("暂无可分享的词条。在对话记录中改正术语后，可在此提交。")}</p>}
      {items.map((r) => (
        <Suggestion key={r.$} itemRef={r} />
      ))}
      <Toggle checked={vm.Consent} onChange={(v: boolean) => set(vm, "Consent", v)}>
        {t("我同意分享勾选的词条（不含录音、对话和 API Key）。将打开预填好的 GitHub Issue，由我确认提交。")}
      </Toggle>
    </Modal>
  );
}

function Suggestion({ itemRef }: { itemRef: Ref }) {
  const item = useVm(itemRef);
  if (!item) return null;
  return (
    <button type="button" role="checkbox" aria-checked={item.Selected} className={`list-item pick ${item.Selected ? "on" : ""}`} onClick={() => set(item, "Selected", !item.Selected)}>
      <i className="check-box" />
      <div className="grow">
        <b>{item.Text}</b>
        <small className="faint">{item.Meta}</small>
      </div>
    </button>
  );
}
