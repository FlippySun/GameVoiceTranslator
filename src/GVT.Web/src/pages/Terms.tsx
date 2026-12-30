import { Download, Pencil, Plus, RotateCcw, Search, Share2, Trash2, Upload, UserRound, Users, EyeOff } from "lucide-react";
import { useRef } from "react";
import { cmd, set, useRoot, useVm } from "../bridge.ts";
import { Btn, Field, Help, PageTitle, Select, Tip, Toggle } from "../components/kit.tsx";
import { t } from "../i18n.ts";

export default function TermsPage() {
  const vm = useRoot("terms");
  const list = useRef<HTMLDivElement>(null);
  const packs = useVm<any[]>(vm.Packs) ?? [];
  const categories = vm.CategoryChoices ?? [];
  const rows = vm.Rows ?? [];
  return (
    <div className="terms">
      <PageTitle title={t("术语")} help={t("按游戏使用对应术语包，翻译和识别更准确。\n你改过的词保存在“我的术语”，软件更新不会覆盖。")}>
        <TermsTools />
      </PageTitle>

      <section className="card pack-card">
        <div className="pack-row">
          <label className="labeled">
            <span className="labeled-head">
              <span>{t("游戏")}</span>
              {vm.PackDescription && <Help text={vm.PackDescription} />}
            </span>
            <PackSelect vm={vm} packs={packs} />
          </label>
          <label className="labeled grow">
            <span className="labeled-head">
              <span>{t("队友情况（可选）")}</span>
              <Help text={t("用英文描述队友以帮助识别口音，如 Teammates are often Australian.\n下一句起生效。")} />
            </span>
            <Field lazy value={vm.TeammateNote} onChange={(v: string) => set(vm, "TeammateNote", v)} />
          </label>
          <div className="row">
            <Tip text={t("导出当前游戏的术语（含我的术语）")}>
              <Btn icon={<Upload size={14} />} onClick={() => cmd(vm, "ExportCommand")}>
                {t("导出")}
              </Btn>
            </Tip>
            <Tip text={t("导入别人分享的术语包（.json）")}>
              <Btn icon={<Download size={14} />} onClick={() => cmd(vm, "ImportCommand")}>
                {t("导入")}
              </Btn>
            </Tip>
          </div>
        </div>
        <Toggle checked={vm.AutoSwitch} onChange={(v: boolean) => set(vm, "AutoSwitch", v)} help={t("根据前台游戏自动切换术语包。手动选择后保持不变，直到换玩另一款游戏。")}>
          {t("玩哪个游戏就自动换成哪个包")}
        </Toggle>
        {vm.Running && <div className="warning inline">{t("正在翻译：术语的修改从下一句开始生效。")}</div>}
      </section>

      <section className="card term-list-card">
        <div className="term-bar">
          <Btn kind="primary" icon={<Plus size={14} />} onClick={() => cmd(vm, "AddTermCommand")}>
            {t("新增术语")}
          </Btn>
          <Select
            value={vm.SelectedCategory?.Key}
            options={categories.map((c: any) => ({ value: c.Key, label: c.Name }))}
            onChange={(key) => set(vm, "SelectedCategory", categories.find((c: any) => c.Key === key))}
          />
          <Toggle checked={vm.MineOnly} onChange={(v: boolean) => set(vm, "MineOnly", v)}>
            {t("只看我的")}
          </Toggle>
          <div className="search-box">
            <Search size={14} />
            <Field value={vm.Search} onChange={(v: string) => set(vm, "Search", v)} placeholder={t("搜索术语或别名")} />
          </div>
          <span className="dim count">{vm.CountText}</span>
        </div>
        <div className="term-rows" ref={list}>
          {rows.map((r: any) => (
            <div key={r.$id} className={`term-row ${r.Kind}`}>
              <div className="cell">
                <b>{r.Zh}</b>
                {r.ZhExtra && <small title={r.ZhExtra}>{r.ZhExtra}</small>}
              </div>
              <div className="cell">
                <b lang="en">{r.En}</b>
                {r.EnExtra && <small title={r.EnExtra}>{r.EnExtra}</small>}
                {r.OtherNames && <small title={r.OtherNames}>{r.OtherNames}</small>}
              </div>
              <span className="chip">{r.CategoryText}</span>
              <span className="source" style={{ color: r.SourceBrush }}>
                {r.SourceText}
              </span>
              <div className="row-actions">
                {r.CanEdit && (
                  <button type="button" className="icon-btn" title={r.EditText} aria-label={r.EditText} onClick={() => cmd(vm, "EditTermCommand", r)}>
                    <Pencil size={13} />
                  </button>
                )}
                <Tip text={r.RemoveTip}>
                  <button type="button" className="icon-btn" aria-label={r.RemoveText} onClick={() => cmd(vm, "RemoveTermCommand", r)}>
                    {r.Kind === "BuiltIn" ? <EyeOff size={13} /> : r.Kind === "Mine" ? <Trash2 size={13} /> : <RotateCcw size={13} />}
                  </button>
                </Tip>
              </div>
            </div>
          ))}
        </div>
      </section>
    </div>
  );
}

function TermsTools() {
  const vm = useRoot("terms");
  return (
    <>
      <Tip text={t("将你改正的词条提交给开发者")}>
        <Btn kind="ghost" icon={<Share2 size={14} />} onClick={() => cmd(vm, "OpenSuggestionsCommand")}>
          {t("帮助改进内置术语包")}
        </Btn>
      </Tip>
      <Tip text={t("浏览和下载其他玩家分享的术语包")}>
        <Btn kind="ghost" icon={<Users size={14} />} onClick={() => cmd(vm, "OpenCommunityCommand")}>
          {t("社区术语包")}
        </Btn>
      </Tip>
      <Tip text={t("填上常一起玩的游戏 ID：翻译里保留原名，队友叫你时提醒")}>
        <Btn icon={<UserRound size={14} />} onClick={() => cmd(vm, "OpenPlayersCommand")}>
          {t("我和队友")}
        </Btn>
      </Tip>
    </>
  );
}

function PackSelect({ vm, packs }: any) {
  return (
    <Select
      className="wide"
      value={vm.SelectedPack?.Id}
      options={packs.map((p: any) => ({ value: p.Id, label: p.Name }))}
      onChange={(id) => set(vm, "SelectedPack", packs.find((p: any) => p.Id === id))}
    />
  );
}
