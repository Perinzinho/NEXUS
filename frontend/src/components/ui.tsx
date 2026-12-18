import { createContext, useCallback, useContext, useEffect, useRef, useState, type ReactNode } from 'react';
import { createPortal } from 'react-dom';
import {
  AlertTriangle, Check, CheckCircle2, ChevronLeft, ChevronRight, Copy, Info, Inbox, RefreshCw, X, XCircle,
} from 'lucide-react';
import { errorMessage } from '../lib/api';

// ---------- Badges e tons ----------
export type Tone = 'green' | 'amber' | 'red' | 'blue' | 'violet' | 'gray';

const TONE_BY_STATUS: Record<string, Tone> = {
  // Produção
  Pending: 'gray', Researching: 'amber', ScriptGeneration: 'amber', Storyboarding: 'amber', AudioGeneration: 'amber',
  VisualGeneration: 'amber', Rendering: 'amber', QualityCheck: 'amber', ReadyToPublish: 'green', Publishing: 'blue',
  Published: 'green', Failed: 'red', Cancelled: 'gray',
  // Publicação
  Scheduled: 'blue', Uploading: 'amber', Processing: 'amber',
  // Conteúdo
  Proposed: 'gray', Approved: 'green', Rejected: 'red', Used: 'blue', Draft: 'gray',
  // Execuções / agentes
  Running: 'amber', Succeeded: 'green', TimedOut: 'amber', Disabled: 'gray', Enabled: 'green',
  // Qualidade
  Passed: 'green',
  // Contas
  Connected: 'green', Disconnected: 'gray', NeedsReauth: 'amber', Error: 'red',
  // Logs
  Information: 'blue', Warning: 'amber', Critical: 'red', Trace: 'gray', Debug: 'gray',
  // Saúde
  healthy: 'green', degraded: 'amber', unhealthy: 'red',
  // Cenas
  ImageReady: 'green',
};

export function toneForStatus(status?: string | null, fallback: Tone = 'gray'): Tone {
  if (!status) return fallback;
  return TONE_BY_STATUS[status] ?? fallback;
}

export function Badge({ tone = 'gray', children, title, className = '' }: { tone?: Tone; children: ReactNode; title?: string; className?: string }) {
  return <span className={`badge badge-${tone} ${className}`} title={title}>{children}</span>;
}

export function StatusBadge({ status, label, tone }: { status?: string | null; label?: string | null; tone?: Tone }) {
  const t = tone ?? toneForStatus(status);
  return (
    <span className={`badge badge-${t}`}>
      <span className="badge-dot" />
      {label || status || '—'}
    </span>
  );
}

export function DemoBadge({ small }: { small?: boolean }) {
  return <span className="badge badge-demo" title="Conteúdo do modo demonstração: simulado, com arquivos locais e sem custo real.">{small ? 'DEMO' : '[DEMO]'}</span>;
}

// ---------- Loading / erros / vazio ----------
export function Spinner({ large }: { large?: boolean }) {
  return <span className={`spinner ${large ? 'lg' : ''}`} aria-label="Carregando" />;
}

export function LoadingBlock({ label = 'Carregando…' }: { label?: string }) {
  return <div className="loading-block"><Spinner /> <span>{label}</span></div>;
}

export function ErrorAlert({ error, onRetry }: { error: unknown; onRetry?: () => void }) {
  if (!error) return null;
  return (
    <div className="alert alert-error" role="alert">
      <AlertTriangle size={16} />
      <div className="grow">
        <div style={{ fontWeight: 600 }}>{errorMessage(error)}</div>
        {onRetry && (
          <button className="btn btn-sm mt-8" onClick={onRetry}><RefreshCw size={13} /> Tentar novamente</button>
        )}
      </div>
    </div>
  );
}

export function EmptyState({ icon, title, children }: { icon?: ReactNode; title: string; children?: ReactNode }) {
  return (
    <div className="empty">
      {icon ?? <Inbox size={30} />}
      <div className="empty-title">{title}</div>
      {children && <div style={{ maxWidth: 520, fontSize: 13 }}>{children}</div>}
    </div>
  );
}

// ---------- Layout helpers ----------
export function PageHead({ title, desc, actions }: { title: ReactNode; desc?: ReactNode; actions?: ReactNode }) {
  return (
    <div className="page-head">
      <div>
        <h1 className="page-title">{title}</h1>
        {desc && <div className="page-desc">{desc}</div>}
      </div>
      {actions && <div className="page-actions">{actions}</div>}
    </div>
  );
}

export function Card({ children, className = '', accent = false }: { children: ReactNode; className?: string; accent?: boolean }) {
  return <section className={`card ${accent ? 'accent' : ''} ${className}`}>{children}</section>;
}

export function SectionCard({ title, subtitle, actions, children, className = '', pad = true, accent = false }: {
  title?: ReactNode; subtitle?: ReactNode; actions?: ReactNode; children: ReactNode; className?: string; pad?: boolean; accent?: boolean;
}) {
  return (
    <section className={`card ${accent ? 'accent' : ''} ${className}`}>
      {(title || actions) && (
        <div className="card-head">
          <div>
            {title && <div className="card-title">{title}</div>}
            {subtitle && <div className="card-sub">{subtitle}</div>}
          </div>
          {actions && <div className="flex items-center gap-8 wrap">{actions}</div>}
        </div>
      )}
      {pad ? <div className="card-body">{children}</div> : children}
    </section>
  );
}

export function StatCard({ label, value, hint, icon, tone = 'green' }: { label: string; value: ReactNode; hint?: ReactNode; icon?: ReactNode; tone?: 'green' | 'amber' | 'blue' | 'red' | 'violet' }) {
  return (
    <div className="card stat">
      <div className="stat-top">
        <div className="stat-label">{label}</div>
        {icon && <div className={`stat-icon ${tone === 'green' ? '' : tone}`}>{icon}</div>}
      </div>
      <div className="stat-value">{value}</div>
      {hint && <div className="stat-hint">{hint}</div>}
    </div>
  );
}

export function ProgressBar({ value, tone, striped }: { value: number; tone?: 'amber' | 'red'; striped?: boolean }) {
  const v = Math.max(0, Math.min(100, value || 0));
  return (
    <div className={`progress ${tone ?? ''} ${striped ? 'striped' : ''}`}>
      <span style={{ width: `${v}%` }} />
    </div>
  );
}

// ---------- Form ----------
export function Field({ label, hint, error, children, className = '' }: { label?: string; hint?: ReactNode; error?: string | null; children: ReactNode; className?: string }) {
  return (
    <label className={`field ${className}`}>
      {label && <span className="field-label">{label}</span>}
      {children}
      {error ? <span className="field-error">{error}</span> : hint ? <span className="field-hint">{hint}</span> : null}
    </label>
  );
}

export function Toggle({ checked, onChange, label, disabled }: { checked: boolean; onChange: (v: boolean) => void; label?: ReactNode; disabled?: boolean }) {
  return (
    <label className="check">
      <input type="checkbox" checked={checked} onChange={(e) => onChange(e.target.checked)} disabled={disabled} />
      {label && <span>{label}</span>}
    </label>
  );
}

// ---------- Modal ----------
export function Modal({ open, onClose, title, children, footer, size = '' }: {
  open: boolean; onClose: () => void; title: ReactNode; children: ReactNode; footer?: ReactNode; size?: '' | 'wide' | 'xwide';
}) {
  useEffect(() => {
    if (!open) return;
    const onKey = (e: KeyboardEvent) => { if (e.key === 'Escape') onClose(); };
    window.addEventListener('keydown', onKey);
    const prev = document.body.style.overflow;
    document.body.style.overflow = 'hidden';
    return () => { window.removeEventListener('keydown', onKey); document.body.style.overflow = prev; };
  }, [open, onClose]);
  if (!open) return null;
  return createPortal(
    <div className="modal-overlay" onMouseDown={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div className={`modal ${size}`} role="dialog" aria-modal="true">
        <div className="modal-head">
          <div className="modal-title">{title}</div>
          <button className="btn btn-ghost btn-icon btn-sm" onClick={onClose} aria-label="Fechar"><X size={16} /></button>
        </div>
        <div className="modal-body">{children}</div>
        {footer && <div className="modal-foot">{footer}</div>}
      </div>
    </div>,
    document.body,
  );
}

// ---------- Paginação ----------
export function Pagination({ page, totalPages, total, pageSize, onPage }: { page: number; totalPages: number; total: number; pageSize: number; onPage: (p: number) => void }) {
  if (total === 0) return null;
  const from = (page - 1) * pageSize + 1;
  const to = Math.min(total, page * pageSize);
  const pages = Math.max(1, totalPages);
  return (
    <div className="pagination">
      <span>Mostrando <strong className="text-green">{from}–{to}</strong> de <strong>{total}</strong></span>
      <div className="pagination-btns">
        <button className="btn btn-sm btn-icon" disabled={page <= 1} onClick={() => onPage(page - 1)} aria-label="Página anterior"><ChevronLeft size={15} /></button>
        <span className="mono" style={{ padding: '0 6px' }}>{page} / {pages}</span>
        <button className="btn btn-sm btn-icon" disabled={page >= pages} onClick={() => onPage(page + 1)} aria-label="Próxima página"><ChevronRight size={15} /></button>
      </div>
    </div>
  );
}

// ---------- Tabs ----------
export function Tabs({ tabs, active, onChange }: { tabs: { id: string; label: ReactNode; count?: number }[]; active: string; onChange: (id: string) => void }) {
  return (
    <div className="tabs" role="tablist">
      {tabs.map((t) => (
        <button key={t.id} role="tab" aria-selected={active === t.id} className={`tab ${active === t.id ? 'active' : ''}`} onClick={() => onChange(t.id)}>
          {t.label}
          {t.count !== undefined && <span className="count">{t.count}</span>}
        </button>
      ))}
    </div>
  );
}

// ---------- Copiar ----------
export function CopyButton({ text, label }: { text: string; label?: string }) {
  const [done, setDone] = useState(false);
  const t = useRef<number | undefined>(undefined);
  const copy = async () => {
    try {
      await navigator.clipboard.writeText(text);
    } catch {
      const ta = document.createElement('textarea');
      ta.value = text; document.body.appendChild(ta); ta.select();
      try { document.execCommand('copy'); } catch { /* ignore */ }
      document.body.removeChild(ta);
    }
    setDone(true);
    window.clearTimeout(t.current);
    t.current = window.setTimeout(() => setDone(false), 1600);
  };
  return (
    <button className="btn btn-sm btn-ghost" onClick={copy} title="Copiar" type="button">
      {done ? <Check size={13} /> : <Copy size={13} />}{label ? <span>{done ? 'Copiado' : label}</span> : null}
    </button>
  );
}

// ---------- Toast ----------
type ToastKind = 'success' | 'error' | 'info';
type ToastItem = { id: number; kind: ToastKind; message: string };
const ToastContext = createContext<{ push: (kind: ToastKind, message: string) => void } | null>(null);

export function ToastProvider({ children }: { children: ReactNode }) {
  const [items, setItems] = useState<ToastItem[]>([]);
  const push = useCallback((kind: ToastKind, message: string) => {
    const id = Date.now() + Math.random();
    setItems((prev) => [...prev.slice(-3), { id, kind, message }]);
    window.setTimeout(() => setItems((prev) => prev.filter((i) => i.id !== id)), kind === 'error' ? 8000 : 4500);
  }, []);
  return (
    <ToastContext.Provider value={{ push }}>
      {children}
      {createPortal(
        <div className="toast-stack">
          {items.map((i) => (
            <div key={i.id} className={`toast ${i.kind}`} role="status">
              {i.kind === 'success' ? <CheckCircle2 size={17} /> : i.kind === 'error' ? <XCircle size={17} /> : <Info size={17} />}
              <div className="grow">{i.message}</div>
              <button className="btn btn-ghost btn-sm btn-icon" onClick={() => setItems((prev) => prev.filter((x) => x.id !== i.id))}><X size={13} /></button>
            </div>
          ))}
        </div>,
        document.body,
      )}
    </ToastContext.Provider>
  );
}

export function useToast() {
  const ctx = useContext(ToastContext);
  if (!ctx) throw new Error('useToast precisa estar dentro de ToastProvider');
  return ctx;
}

// ---------- Selects auxiliares ----------
export const PRODUCTION_STATUS_OPTIONS: { value: string; label: string }[] = [
  { value: 'Pending', label: 'Na fila' },
  { value: 'Researching', label: 'Pesquisando' },
  { value: 'ScriptGeneration', label: 'Gerando roteiro' },
  { value: 'Storyboarding', label: 'Criando storyboard' },
  { value: 'AudioGeneration', label: 'Gerando narração' },
  { value: 'VisualGeneration', label: 'Gerando imagens' },
  { value: 'Rendering', label: 'Renderizando vídeo' },
  { value: 'QualityCheck', label: 'Controle de qualidade' },
  { value: 'ReadyToPublish', label: 'Pronto para publicar' },
  { value: 'Publishing', label: 'Publicando' },
  { value: 'Published', label: 'Publicado' },
  { value: 'Failed', label: 'Falhou' },
  { value: 'Cancelled', label: 'Cancelado' },
];

export const CATEGORY_OPTIONS: { value: string; label: string }[] = [
  { value: 'Mystery', label: 'Mistérios' },
  { value: 'History', label: 'História' },
  { value: 'AbandonedPlace', label: 'Lugares abandonados' },
  { value: 'Legend', label: 'Lendas' },
  { value: 'Unexplained', label: 'Fenômenos inexplicados' },
  { value: 'Curiosities', label: 'Curiosidades' },
];

export const PLATFORM_OPTIONS: { value: string; label: string }[] = [
  { value: 'YouTubeShorts', label: 'YouTube Shorts' },
  { value: 'InstagramReels', label: 'Instagram Reels' },
  { value: 'TikTok', label: 'TikTok' },
];

export const PUBLICATION_STATUS_OPTIONS: { value: string; label: string }[] = [
  { value: 'Pending', label: 'Pendente' },
  { value: 'Scheduled', label: 'Agendada' },
  { value: 'Uploading', label: 'Enviando' },
  { value: 'Processing', label: 'Processando' },
  { value: 'Published', label: 'Publicada' },
  { value: 'Failed', label: 'Falhou' },
  { value: 'Cancelled', label: 'Cancelada' },
];

export function categoryLabel(value?: string | null): string {
  return CATEGORY_OPTIONS.find((c) => c.value === value)?.label ?? value ?? '—';
}

export function platformLabel(value?: string | null): string {
  return PLATFORM_OPTIONS.find((p) => p.value === value)?.label ?? value ?? '—';
}
