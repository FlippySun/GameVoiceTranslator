// 数据页：最近 30 天花费、最近 20 局的延迟和句数。都是本机已有的记录。
import { BarChart, LineChart } from "echarts/charts";
import { GridComponent, LegendComponent, TooltipComponent } from "echarts/components";
import * as echarts from "echarts/core";
import { CanvasRenderer } from "echarts/renderers";
import { RefreshCw, Table2 } from "lucide-react";
import { useEffect, useRef, useState } from "react";
import { cmd, useRoot, useVm, type Ref } from "../bridge.ts";
import { Btn, PageTitle } from "../components/kit.tsx";
import { t } from "../i18n.ts";

echarts.use([BarChart, LineChart, GridComponent, LegendComponent, TooltipComponent, CanvasRenderer]);

type Series = { name: string; color: string; values: (number | null)[] };

export default function DataPage() {
  const vm = useRoot("data");
  const shell = useRoot("shell");
  useEffect(() => {
    cmd(vm, "LoadCommand");
  }, []);
  const days: any[] = vm.Days ?? [];
  const sessions: any[] = vm.Sessions ?? [];

  const total = days.reduce((s, d) => s + d.Asr + d.Translate + d.Speech, 0);
  const active = days.filter((d) => d.Asr + d.Translate + d.Speech > 0).length;
  const sum = (key: string) => sessions.reduce((s, p) => s + p[key], 0);
  const average = (key: string) => {
    const v = sessions.map((p) => p[key]).filter((x) => x != null) as number[];
    return v.length ? `${(v.reduce((a, b) => a + b, 0) / v.length).toFixed(2)} s` : "—";
  };
  const money = (v: number) => "¥" + v.toFixed(v < 1 ? 3 : 2);

  return (
    <>
      <PageTitle title={t("数据")} help={t("花费按公开单价估算（未扣免费额度），以阿里云账单为准。延迟和句数来自本机日志。")}>
        {vm.Loading && <span className="dim">{t("正在读取…")}</span>}
        <Btn kind="ghost" icon={<RefreshCw size={14} />} onClick={() => cmd(vm, "LoadCommand")}>
          {t("刷新")}
        </Btn>
      </PageTitle>

      <div className="tiles">
        <Tile label={t("近 30 天花费")} value={money(total)} note={t("{0} 天用过", active)} />
        <Tile label={t("今天")} value={<TodayCost budget={shell.Budget} />} />
        <Tile label={t("我说给队友的平均延迟")} value={average("SendLatency")} note={t("近 {0} 局", sessions.length)} />
        <Tile label={t("听懂队友的平均延迟")} value={average("RecvLatency")} note={t("近 {0} 局", sessions.length)} />
        <Tile label={t("近 20 局句数")} value={String(sum("Sent") + sum("Received"))} note={t("我 {0} · 队友 {1}", sum("Sent"), sum("Received"))} />
      </div>

      <ChartCard
        title={t("每天花费")}
        labels={days.map((d) => d.Day)}
        series={[
          { name: t("语音识别"), color: "--c-asr", values: days.map((d) => d.Asr) },
          { name: t("翻译"), color: "--c-tr", values: days.map((d) => d.Translate) },
          { name: t("语音合成"), color: "--c-tts", values: days.map((d) => d.Speech) },
        ]}
        kind="bar"
        stacked
        format={money}
        empty={total === 0 ? t("还没有花费记录") : ""}
      />
      <div className="grid two">
        <ChartCard
          title={t("每局平均延迟（秒）")}
          labels={sessions.map((p) => p.Start)}
          series={[
            { name: t("我 → 队友"), color: "--c-me", values: sessions.map((p) => p.SendLatency) },
            { name: t("队友 → 我"), color: "--c-mate", values: sessions.map((p) => p.RecvLatency) },
          ]}
          kind="line"
          format={(v) => `${v} s`}
          empty={sessions.length === 0 ? t("还没有历史记录") : ""}
        />
        <ChartCard
          title={t("每局句数")}
          labels={sessions.map((p) => p.Start)}
          series={[
            { name: t("我"), color: "--c-me", values: sessions.map((p) => p.Sent) },
            { name: t("队友"), color: "--c-mate", values: sessions.map((p) => p.Received) },
          ]}
          kind="bar"
          stacked
          format={(v) => String(v)}
          empty={sessions.length === 0 ? t("还没有历史记录") : ""}
        />
      </div>
    </>
  );
}

function TodayCost({ budget }: { budget: Ref }) {
  const b = useVm(budget);
  return <>{b?.Today ?? "—"}</>;
}

function Tile({ label, value, note }: any) {
  return (
    <div className="tile card">
      <span>{label}</span>
      <b>{value}</b>
      <small>{note}</small>
    </div>
  );
}

function ChartCard({ title, labels, series, kind, stacked, format, empty }: { title: string; labels: string[]; series: Series[]; kind: "bar" | "line"; stacked?: boolean; format: (v: number) => string; empty?: string }) {
  const [table, setTable] = useState(false);
  return (
    <section className="card chart-card">
      <header className="card-head">
        <h3>{title}</h3>
        <div className="tools">
          <Btn kind="ghost" icon={<Table2 size={13} />} aria-pressed={table} onClick={() => setTable(!table)}>
            {table ? t("看图表") : t("看表格")}
          </Btn>
        </div>
      </header>
      {empty ? (
        <div className="empty chart">
          <p>{empty}</p>
        </div>
      ) : table ? (
        <div className="chart data-table">
          <table>
            <thead>
              <tr>
                <th />
                {series.map((s) => (
                  <th key={s.name}>{s.name}</th>
                ))}
              </tr>
            </thead>
            <tbody>
              {labels
                .map((label, i) => (
                  <tr key={label + i}>
                    <td>{label}</td>
                    {series.map((s) => (
                      <td key={s.name}>{s.values[i] == null ? "—" : format(s.values[i]!)}</td>
                    ))}
                  </tr>
                ))
                .reverse()}
            </tbody>
          </table>
        </div>
      ) : (
        <Chart labels={labels} series={series} kind={kind} stacked={stacked} format={format} />
      )}
    </section>
  );
}

function Chart({ labels, series, kind, stacked, format }: any) {
  const box = useRef<HTMLDivElement>(null);
  const chart = useRef<echarts.ECharts | null>(null);
  const [theme, setTheme] = useState(0);

  useEffect(() => {
    const instance = echarts.init(box.current!);
    chart.current = instance;
    const size = new ResizeObserver(() => instance.resize());
    size.observe(box.current!);
    const themes = new MutationObserver(() => setTheme((n) => n + 1));
    themes.observe(document.documentElement, { attributes: true, attributeFilter: ["data-style", "data-mode"] });
    return () => {
      size.disconnect();
      themes.disconnect();
      instance.dispose();
    };
  }, []);

  useEffect(() => {
    const css = getComputedStyle(box.current!);
    const v = (name: string) => css.getPropertyValue(name).trim();
    const axis = { color: v("--dim"), fontSize: 11 };
    chart.current!.setOption(
      {
        animationDuration: 500,
        color: series.map((s: Series) => v(s.color)),
        textStyle: { fontFamily: css.fontFamily },
        grid: { left: 4, right: 8, top: 34, bottom: 4, containLabel: true },
        legend: { top: 0, right: 0, itemWidth: 10, itemHeight: 10, icon: "roundRect", textStyle: { color: v("--dim") } },
        tooltip: {
          trigger: "axis",
          confine: true,
          backgroundColor: v("--menu"),
          borderColor: v("--line"),
          textStyle: { color: v("--text"), fontSize: 12 },
          valueFormatter: (x: any) => (x == null ? "—" : format(x)),
          axisPointer: { type: kind === "bar" ? "shadow" : "line", shadowStyle: { color: v("--hover") }, lineStyle: { color: v("--line-strong") } },
        },
        xAxis: { type: "category", data: labels, axisLabel: axis, axisTick: { show: false }, axisLine: { lineStyle: { color: v("--line-strong") } } },
        yAxis: { type: "value", axisLabel: axis, splitLine: { lineStyle: { color: v("--line") } } },
        series: series.map((s: Series, i: number) =>
          kind === "bar"
            ? {
                name: s.name,
                type: "bar",
                stack: stacked ? "all" : undefined,
                data: s.values,
                barMaxWidth: 18,
                // 堆叠的段之间留一条底色缝；只有最上面一段是圆角
                itemStyle: { borderColor: v("--chart-surface"), borderWidth: 1, borderRadius: i === series.length - 1 ? [4, 4, 0, 0] : 0 },
              }
            : { name: s.name, type: "line", data: s.values, connectNulls: true, symbol: "circle", symbolSize: 8, lineStyle: { width: 2 }, itemStyle: { borderColor: v("--chart-surface"), borderWidth: 2 } },
        ),
      },
      true,
    );
  }, [labels, series, kind, stacked, format, theme]);

  return <div ref={box} className="chart" />;
}
