// Formatação pt-BR para datas, dinheiro, números e durações.

const dtf = new Intl.DateTimeFormat('pt-BR', { day: '2-digit', month: '2-digit', year: 'numeric', hour: '2-digit', minute: '2-digit' });
const df = new Intl.DateTimeFormat('pt-BR', { day: '2-digit', month: '2-digit', year: 'numeric' });
const tf = new Intl.DateTimeFormat('pt-BR', { hour: '2-digit', minute: '2-digit' });
const nf0 = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 0 });
const nf1 = new Intl.NumberFormat('pt-BR', { maximumFractionDigits: 1 });
const nf2 = new Intl.NumberFormat('pt-BR', { minimumFractionDigits: 2, maximumFractionDigits: 2 });

function toDate(value?: string | Date | null): Date | null {
  if (!value) return null;
  const d = value instanceof Date ? value : new Date(value);
  return Number.isNaN(d.getTime()) ? null : d;
}

export function fmtDateTime(value?: string | Date | null): string {
  const d = toDate(value);
  return d ? dtf.format(d).replace(',', '') : '—';
}

export function fmtDate(value?: string | Date | null): string {
  const d = toDate(value);
  return d ? df.format(d) : '—';
}

export function fmtTime(value?: string | Date | null): string {
  const d = toDate(value);
  return d ? tf.format(d) : '—';
}

export function fmtRelative(value?: string | Date | null): string {
  const d = toDate(value);
  if (!d) return '—';
  const diff = Date.now() - d.getTime();
  const abs = Math.abs(diff);
  const future = diff < 0;
  const s = Math.round(abs / 1000);
  let out: string;
  if (s < 45) out = 'agora';
  else if (s < 3600) out = `${Math.round(s / 60)} min`;
  else if (s < 86400) out = `${Math.round(s / 3600)} h`;
  else if (s < 86400 * 30) out = `${Math.round(s / 86400)} d`;
  else out = df.format(d);
  if (out === 'agora') return out;
  return future ? `em ${out}` : `há ${out}`;
}

export function fmtNumber(value?: number | null, decimals = 0): string {
  if (value === undefined || value === null || Number.isNaN(value)) return '—';
  return decimals === 0 ? nf0.format(value) : decimals === 1 ? nf1.format(value) : nf2.format(value);
}

export function fmtCompact(value?: number | null): string {
  if (value === undefined || value === null) return '—';
  const abs = Math.abs(value);
  if (abs >= 1_000_000_000) return `${nf1.format(value / 1_000_000_000)} bi`;
  if (abs >= 1_000_000) return `${nf1.format(value / 1_000_000)} mi`;
  if (abs >= 10_000) return `${nf1.format(value / 1000)} mil`;
  return nf0.format(value);
}

/** Valores em dólar: mais casas quando o valor é pequeno (custos de API costumam ser frações de centavo). */
export function fmtUsd(value?: number | null, compact = false): string {
  if (value === undefined || value === null || Number.isNaN(value)) return '—';
  const abs = Math.abs(value);
  if (value !== 0 && abs < 0.01) return `US$ ${value.toFixed(5).replace('.', ',')}`;
  if (!compact && value !== 0 && abs < 1) return `US$ ${value.toFixed(4).replace('.', ',')}`;
  return `US$ ${nf2.format(value)}`;
}

export function fmtMoney(value?: number | null, currency = 'BRL'): string {
  if (value === undefined || value === null || Number.isNaN(value)) return '—';
  try {
    return new Intl.NumberFormat('pt-BR', { style: 'currency', currency }).format(value);
  } catch {
    return `${nf2.format(value)} ${currency}`;
  }
}

export function fmtBytes(value?: number | null): string {
  if (value === undefined || value === null) return '—';
  if (value < 1024) return `${value} B`;
  if (value < 1024 * 1024) return `${nf1.format(value / 1024)} KB`;
  if (value < 1024 * 1024 * 1024) return `${nf1.format(value / (1024 * 1024))} MB`;
  return `${nf2.format(value / (1024 * 1024 * 1024))} GB`;
}

export function fmtDuration(seconds?: number | null): string {
  if (seconds === undefined || seconds === null || Number.isNaN(seconds)) return '—';
  const total = Math.max(0, Math.round(seconds));
  const m = Math.floor(total / 60);
  const s = total % 60;
  return `${m}:${String(s).padStart(2, '0')}`;
}

export function fmtSeconds(value?: number | null): string {
  if (value === undefined || value === null) return '—';
  if (value < 60) return `${nf1.format(value)} s`;
  return `${Math.floor(value / 60)} min ${Math.round(value % 60)} s`;
}

export function fmtMs(ms?: number | null): string {
  if (ms === undefined || ms === null) return '—';
  if (ms < 1000) return `${Math.round(ms)} ms`;
  return `${nf1.format(ms / 1000)} s`;
}

export function fmtPercent(value?: number | null, decimals = 1): string {
  if (value === undefined || value === null || Number.isNaN(value)) return '—';
  return `${new Intl.NumberFormat('pt-BR', { maximumFractionDigits: decimals, minimumFractionDigits: 0 }).format(value)}%`;
}

/** Converte uma data local (input datetime-local) para ISO UTC. */
export function localInputToIso(value?: string | null): string | null {
  if (!value) return null;
  const d = new Date(value);
  return Number.isNaN(d.getTime()) ? null : d.toISOString();
}

/** Converte ISO para valor de <input type="datetime-local"> no fuso local. */
export function isoToLocalInput(value?: string | null): string {
  const d = toDate(value);
  if (!d) return '';
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

export function dateKey(d: Date): string {
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}`;
}

export function shortRef(id?: string | null): string {
  return id ? id.slice(0, 8) : '—';
}

export function initials(name?: string | null): string {
  if (!name) return 'N';
  return name.trim().split(/\s+/).slice(0, 2).map((p) => p[0]?.toUpperCase() ?? '').join('') || 'N';
}
