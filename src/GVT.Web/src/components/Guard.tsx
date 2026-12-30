// 网页里的错误记进程序日志；某一页出错只影响那一页，不让整个窗口变黑。
import { Component, type ReactNode } from "react";
import { act } from "../bridge.ts";
import { t } from "../i18n.ts";

const report = (text: string) => act("jsError", text.slice(0, 2000));

export function reportErrors() {
  window.addEventListener("error", (e) => report(`${e.message}\n${e.error?.stack ?? ""}`));
  window.addEventListener("unhandledrejection", (e) => report(String(e.reason?.stack ?? e.reason)));
}

export class Guard extends Component<{ children: ReactNode }, { failed: boolean }> {
  state = { failed: false };
  static getDerivedStateFromError() {
    return { failed: true };
  }
  componentDidCatch(error: Error, info: { componentStack?: string | null }) {
    report(`${error.stack ?? error}\n${info.componentStack ?? ""}`);
  }
  render() {
    if (!this.state.failed) return this.props.children;
    return (
      <div className="empty tall">
        <p>{t("这一页显示出错了，详情见“诊断与日志”。")}</p>
        <button type="button" className="btn" onClick={() => this.setState({ failed: false })}>
          {t("重试")}
        </button>
      </div>
    );
  }
}
