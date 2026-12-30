// 主窗口的各个弹窗。开关状态都在程序端，这里只照着显示。
import { useRoot, useVm, type Ref } from "../bridge.ts";
import { CloseDialog, FeedbackDialog, HistoryDialog, SpeakerDialog } from "./Basic.tsx";
import { ReviewDialog } from "./Review.tsx";
import { SessionDialog, SoundCheckDialog, WhatsNewDialog } from "./Session.tsx";
import { CommunityDialog, PlayersDialog, SuggestionsDialog, TermEditor } from "./TermDialogs.tsx";

export function Dialogs() {
  const shell = useRoot("shell");
  const terms = useRoot("terms");
  return (
    <>
      <Held refTo={shell.History}>{(vm) => <HistoryDialog vm={vm} />}</Held>
      <SessionDialog />
      <ReviewDialog />
      <Held refTo={shell.Feedback}>{(vm) => <FeedbackDialog vm={vm} />}</Held>
      <Held refTo={shell.Speaker}>{(vm) => <SpeakerDialog vm={vm} />}</Held>
      <TermEditor />
      <Held refTo={terms.Players}>{(vm) => <PlayersDialog vm={vm} />}</Held>
      <Held refTo={terms.Community}>{(vm) => <CommunityDialog vm={vm} />}</Held>
      <Held refTo={terms.Suggestions}>{(vm) => <SuggestionsDialog vm={vm} />}</Held>
      <WhatsNewDialog />
      <SoundCheckDialog />
      <Held refTo={shell.Close}>{(vm) => <CloseDialog vm={vm} />}</Held>
    </>
  );
}

/** 按引用取到子对象后再渲染。 */
function Held({ refTo, children }: { refTo: Ref | undefined; children: (vm: any) => any }) {
  const vm = useVm(refTo);
  return vm ? children(vm) : null;
}
