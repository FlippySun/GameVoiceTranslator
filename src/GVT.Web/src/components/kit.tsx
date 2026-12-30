// 通用控件：交互用 Radix（键盘、焦点、弹层都处理好了），样子在 styles/*.css 里按风格换。
import { Dialog, Popover, Select as RSelect, Slider as RSlider, Switch, Tooltip } from "radix-ui";
import { Check, ChevronDown, HelpCircle, X } from "lucide-react";
import { useEffect, useRef, useState, type ReactNode } from "react";
import { t } from "../i18n.ts";

export function Btn({ children, kind = "", icon, className = "", ...rest }: any) {
  return (
    <button type="button" className={`btn ${kind} ${className}`} {...rest}>
      {icon}
      {children}
    </button>
  );
}

export function Card({ title, help, tools, children, className = "", ...rest }: any) {
  return (
    <section className={`card ${className}`} {...rest}>
      {(title || tools) && (
        <header className="card-head">
          {title && <h3>{title}</h3>}
          {help && <Help text={help} />}
          <div className="tools">{tools}</div>
        </header>
      )}
      {children}
    </section>
  );
}

export function Tip({ text, children }: { text?: string; children: ReactNode }) {
  if (!text) return <>{children}</>;
  return (
    <Tooltip.Root>
      <Tooltip.Trigger asChild>{children}</Tooltip.Trigger>
      <Tooltip.Portal>
        <Tooltip.Content className="tip" sideOffset={6} collisionPadding={8}>
          {text}
        </Tooltip.Content>
      </Tooltip.Portal>
    </Tooltip.Root>
  );
}

export function Help({ text }: { text: string }) {
  return (
    <Tip text={text}>
      <button type="button" className="help" aria-label={text}>
        <HelpCircle size={14} />
      </button>
    </Tip>
  );
}

export function Toggle({ checked, onChange, children, disabled, help }: any) {
  return (
    <div className={`toggle-row ${disabled ? "disabled" : ""}`}>
      <label>
        <Switch.Root className="switch" checked={!!checked} disabled={disabled} onCheckedChange={onChange}>
          <Switch.Thumb className="thumb" />
        </Switch.Root>
        <span>{children}</span>
      </label>
      {help && <Help text={help} />}
    </div>
  );
}

export type Option = { value: any; label: ReactNode };

export function Segmented({ value, options, onChange, className = "" }: { value: any; options: Option[]; onChange: (v: any) => void; className?: string }) {
  return (
    <div className={`seg ${className}`} role="radiogroup">
      {options.map((o) => (
        <button type="button" role="radio" aria-checked={o.value === value} key={String(o.value)} className={o.value === value ? "on" : ""} onClick={() => onChange(o.value)}>
          {o.label}
        </button>
      ))}
    </div>
  );
}

export function Select({ value, options, onChange, className = "", placeholder = "" }: { value: any; options: Option[]; onChange: (v: any) => void; className?: string; placeholder?: string }) {
  // Radix 的值只能是字符串：用序号对应
  const index = options.findIndex((o) => o.value === value);
  return (
    <RSelect.Root value={index < 0 ? "" : String(index)} onValueChange={(v) => onChange(options[+v].value)}>
      <RSelect.Trigger className={`select ${className}`}>
        <span className="select-value">
          <RSelect.Value placeholder={placeholder} />
        </span>
        <ChevronDown size={14} />
      </RSelect.Trigger>
      <RSelect.Portal>
        <RSelect.Content className="menu" position="popper" sideOffset={6} collisionPadding={8}>
          <RSelect.Viewport>
            {options.map((o, i) => (
              <RSelect.Item className="menu-item" key={i} value={String(i)}>
                <RSelect.ItemText>{o.label}</RSelect.ItemText>
                <RSelect.ItemIndicator>
                  <Check size={14} />
                </RSelect.ItemIndicator>
              </RSelect.Item>
            ))}
          </RSelect.Viewport>
        </RSelect.Content>
      </RSelect.Portal>
    </RSelect.Root>
  );
}

export function Slider({ value, min, max, step, onChange }: any) {
  // 拖动时以手上的位置为准，松手后跟着程序的值
  const [drag, setDrag] = useState<number | null>(null);
  return (
    <RSlider.Root
      className="slider"
      min={min}
      max={max}
      step={step}
      value={[drag ?? value ?? min]}
      onValueChange={([v]) => {
        setDrag(v);
        onChange(v);
      }}
      onValueCommit={() => setDrag(null)}
    >
      <RSlider.Track className="track">
        <RSlider.Range className="range" />
      </RSlider.Track>
      <RSlider.Thumb className="knob" />
    </RSlider.Root>
  );
}

/**
 * 输入框：打字时只认本地的值（中文输入法组字期间不回传，光标不会跳），不在输入时跟着程序的值。
 * lazy = 离开输入框才回传。
 */
export function Field({ value, onChange, lazy, area, onBlur, onEnter, inputRef, ...rest }: any) {
  const [local, setLocal] = useState<string>(value ?? "");
  const focused = useRef(false);
  const composing = useRef(false);
  useEffect(() => {
    if (!focused.current || !composing.current) setLocal(value ?? "");
  }, [value]);
  const commit = (v: string) => {
    if (v !== (value ?? "")) onChange(v);
  };
  const Tag: any = area ? "textarea" : "input";
  return (
    <Tag
      {...rest}
      ref={inputRef}
      className={`field ${rest.className ?? ""}`}
      value={local}
      spellCheck={false}
      onFocus={() => (focused.current = true)}
      onBlur={() => {
        focused.current = false;
        commit(local);
        onBlur?.();
      }}
      onCompositionStart={() => (composing.current = true)}
      onCompositionEnd={(e: any) => {
        composing.current = false;
        if (!lazy) commit(e.target.value);
      }}
      onChange={(e: any) => {
        setLocal(e.target.value);
        if (!lazy && !composing.current) commit(e.target.value);
      }}
      onKeyDown={(e: any) => {
        if (e.key === "Enter" && !area && !composing.current && !e.nativeEvent.isComposing) {
          commit(local);
          onEnter?.();
        }
      }}
    />
  );
}

export function Modal({ open, onClose, title, sub, children, footer, className = "", closable = true, onEscape }: any) {
  return (
    <Dialog.Root open={!!open} onOpenChange={(o) => !o && onClose?.()}>
      <Dialog.Portal>
        <Dialog.Overlay className="overlay" />
        <Dialog.Content className={`modal ${className}`} aria-describedby={undefined} onInteractOutside={(e) => e.preventDefault()} onEscapeKeyDown={onEscape}>
          <header>
            <div>
              <Dialog.Title>{title}</Dialog.Title>
              {sub && <p className="dim">{sub}</p>}
            </div>
            {closable && (
              <Tip text={t("关闭")}>
                <button type="button" className="icon-btn" onClick={onClose}>
                  <X size={16} />
                </button>
              </Tip>
            )}
          </header>
          <div className="modal-body">{children}</div>
          {footer && <footer>{footer}</footer>}
        </Dialog.Content>
      </Dialog.Portal>
    </Dialog.Root>
  );
}

export function Pop({ trigger, children, open, onOpenChange, className = "", align = "end" }: any) {
  return (
    <Popover.Root open={open} onOpenChange={onOpenChange}>
      <Popover.Trigger asChild>{trigger}</Popover.Trigger>
      <Popover.Portal>
        <Popover.Content className={`menu pop ${className}`} sideOffset={8} collisionPadding={12} align={align}>
          {children}
        </Popover.Content>
      </Popover.Portal>
    </Popover.Root>
  );
}

export function Labeled({ label, help, value, children, className = "" }: any) {
  return (
    <div className={`labeled ${className}`}>
      <div className="labeled-head">
        <span>{label}</span>
        {help && <Help text={help} />}
        {value != null && <b>{value}</b>}
      </div>
      {children}
    </div>
  );
}

export function PageTitle({ title, help, children }: any) {
  return (
    <div className="page-title">
      <h2>{title}</h2>
      {help && <Help text={help} />}
      <div className="tools">{children}</div>
    </div>
  );
}
