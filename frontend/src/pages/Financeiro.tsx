import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Area, AreaChart, Bar, BarChart, CartesianGrid, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis,
} from 'recharts';
import {
  AlertTriangle, Ban, CheckCircle2, CircleDollarSign, Coins, Pencil, Plus, RefreshCw, Search, ShieldAlert, Trash2, TrendingUp, Wallet,
} from 'lucide-react';
import { api, errorMessage, type Paged } from '../lib/api';
import { fmtCompact, fmtDateTime, fmtMoney, fmtNumber, fmtRelative, fmtUsd } from '../lib/format';
import {
  Badge, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, Modal, PageHead, Pagination, PLATFORM_OPTIONS, SectionCard,
  StatCard, Tabs, categoryLabel, platformLabel, useToast,
} from '../components/ui';

type Channel = { id: string; name: string };
type VideoLite = { id: string; code: string; title: string; channelId: string };
type CostSummary = {
  currency: string; todayRealUsd: number; monthRealUsd: number; periodRealUsd: number; allTimeRealUsd: number;
  periodDemoUsd: number; allTimeDemoUsd: number; periodRealCount: number;
  byCategory: { category: string; categoryLabel: string; count: number; amountUsd: number }[];
  byProvider: { provider: string; count: number; amountUsd: number }[];
  daily: { date: string; realUsd: number; demoUsd: number }[];
};
type RevenueSummary = {
  note: string;
  byCurrency: { currency: string; total: number; period: number; count: number }[];
  periodCount: number;
  bySource: { source: string; sourceLabel: string; currency: string; count: number; amount: number }[];
  byMonth: { month: string; currency: string; amount: number }[];
};
type Budget = {
  dailyLimitUsd: number; monthlyLimitUsd: number; spentTodayUsd: number; spentThisMonthUsd: number;
  dailyProductionLimit: number; productionsToday: number; paused: boolean; pauseIsAuto: boolean; pauseReason: string | null;
  budgetExceeded: boolean; canStartRealProduction: boolean; blockReason: string | null; consecutiveFailures: number;
  autoPauseErrorThreshold: number;
};
type Summary = { windowDays: number; from: string; to: string; now: string; costs: CostSummary; revenues: RevenueSummary; budget: Budget };
type CostItem = {
  id: string; category: string; categoryLabel: string; provider: string; model: string | null; description: string; quantity: number;
  unit: string; unitCostUsd: number; amountUsd: number; isDemo: boolean; createdAt: string; productionId: string | null;
  productionRef: string | null; channelId: string | null; channelName: string | null; agentExecutionId: string | null;
};
type RevenueItem = {
  id: string; channelId: string | null; channelName: string | null; videoId: string | null; videoTitle: string | null; videoCode: string | null;
  publicationId: string | null; platform: string | null; platformLabel: string | null; source: string; sourceLabel: string;
  amount: number; currency: string; description: string; receivedAt: string; createdAt: string;
};

const COST_CATEGORIES = [
  { value: 'Llm', label: 'LLM (texto)' }, { value: 'Tts', label: 'Voz (TTS)' }, { value: 'Image', label: 'Imagens' },
  { value: 'Music', label: 'Música' }, { value: 'Infrastructure', label: 'Infraestrutura' }, { value: 'Other', label: 'Outros' },
];
const REVENUE_SOURCES = [
  { value: 'AdSense', label: 'AdSense / monetização de plataforma' }, { value: 'BrandDeal', label: 'Parceria de marca (brand deal)' },
  { value: 'Affiliate', label: 'Afiliados' }, { value: 'Sponsorship', label: 'Patrocínio' }, { value: 'Other', label: 'Outros' },
];
const CURRENCIES = ['BRL', 'USD', 'EUR'];
const DAY_OPTIONS = [7, 30, 90, 365];
const PALETTE = ['#2df598', '#5cb8ff', '#b393ff', '#f7b955', '#4fe3e0', '#ff6675'];
const TOOLTIP = { background: '#0b1412', border: '1px solid #26433c', borderRadius: 10, fontSize: 12, color: '#e8f4f0', labelStyle: { color: '#88a39b', fontSize: 11 } };

function sp(params: Record<string, unknown>) {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') q.set(k, String(v));
  const s = q.toString();
  return s ? `?${s}` : '';
}

export default function Financeiro() {
  const qc = useQueryClient();
  const toast = useToast();
  const [days, setDays] = useState(30);
  const [tab, setTab] = useState<'costs' | 'revenues'>('costs');
  const [busy, setBusy] = useState<string | null>(null);

  // filtros de custos
  const [costCategory, setCostCategory] = useState('');
  const [costOrigin, setCostOrigin] = useState('');
  const [costQ, setCostQ] = useState('');
  const [costQDebounced, setCostQDebounced] = useState('');
  const [costPage, setCostPage] = useState(1);
  useEffect(() => { const t = window.setTimeout(() => { setCostQDebounced(costQ); setCostPage(1); }, 350); return () => window.clearTimeout(t); }, [costQ]);
  useEffect(() => { setCostPage(1); }, [costCategory, costOrigin]);

  // filtros de receitas
  const [revSource, setRevSource] = useState('');
  const [revCurrency, setRevCurrency] = useState('');
  const [revChannel, setRevChannel] = useState('');
  const [revPage, setRevPage] = useState(1);
  useEffect(() => { setRevPage(1); }, [revSource, revCurrency, revChannel]);

  const [editRevenue, setEditRevenue] = useState<RevenueItem | 'new' | null>(null);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels') });
  const summary = useQuery({ queryKey: ['finance-summary', days], queryFn: () => api<Summary>(`/finance/summary${sp({ days })}`), refetchInterval: 30000 });
  const costs = useQuery({
    queryKey: ['finance-costs', { costCategory, costOrigin, costQDebounced, costPage }],
    queryFn: () => api<Paged<CostItem> & { sumRealUsd: number; sumDemoUsd: number }>(`/finance/costs${sp({ category: costCategory, isDemo: costOrigin, q: costQDebounced, page: costPage, pageSize: 15 })}`),
    enabled: tab === 'costs',
  });
  const revenues = useQuery({
    queryKey: ['finance-revenues', { revSource, revCurrency, revChannel, revPage }],
    queryFn: () => api<Paged<RevenueItem>>(`/finance/revenues${sp({ source: revSource, currency: revCurrency, channelId: revChannel, page: revPage, pageSize: 15 })}`),
    enabled: tab === 'revenues',
  });

  const refresh = () => {
    qc.invalidateQueries({ queryKey: ['finance-summary'] });
    qc.invalidateQueries({ queryKey: ['finance-costs'] });
    qc.invalidateQueries({ queryKey: ['finance-revenues'] });
    qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
    qc.invalidateQueries({ queryKey: ['settings'] });
  };

  const togglePause = async () => {
    const s = summary.data;
    if (!s) return;
    if (s.budget.paused) {
      if (!window.confirm('Retomar a automação? Novas produções reais voltarão a poder ser iniciadas conforme os limites.')) return;
    } else if (!window.confirm('Pausar toda a automação agora? Produções em andamento terminam, mas novas não serão iniciadas.')) return;
    setBusy('pause');
    try {
      const res = s.budget.paused ? await api('/settings/resume', { method: 'POST' }) : await api('/settings/pause', { method: 'POST', body: { reason: 'Pausada manualmente pelo operador na tela Financeiro.' } });
      toast.push('success', res.message || 'Estado atualizado.');
      refresh();
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setBusy(null);
    }
  };

  const removeRevenue = async (r: RevenueItem) => {
    if (!window.confirm(`Excluir a receita de ${fmtMoney(r.amount, r.currency)} (${r.sourceLabel})?`)) return;
    try {
      const res = await api<{ message: string }>(`/finance/revenues/${r.id}`, { method: 'DELETE' });
      toast.push('success', res.message);
      refresh();
    } catch (err) {
      toast.push('error', errorMessage(err));
    }
  };

  const s = summary.data;
  const realTotalPeriod = s?.revenues.byCurrency.reduce((acc, c) => acc + c.period, 0) ?? 0;
  const chartDaily = useMemo(() => (s?.costs.daily ?? []).map((d) => ({ ...d, label: d.date.slice(5).split('-').reverse().join('/') })), [s?.costs.daily]);

  return (
    <>
      <PageHead
        title="Financeiro"
        desc="Custos reais das APIs externas, orçamento e limites, produção diária, pausa automática e receitas registradas manualmente. Custos do modo [DEMO] são contabilizados à parte e nunca geram cobrança real."
        actions={
          <>
            <select className="select select-sm" style={{ width: 'auto' }} value={days} onChange={(e) => setDays(Number(e.target.value))} aria-label="Período">
              {DAY_OPTIONS.map((d) => <option key={d} value={d}>Últimos {d} dias</option>)}
            </select>
            <button className="btn" onClick={() => { refresh(); summary.refetch(); }} disabled={summary.isFetching}><RefreshCw size={14} className={summary.isFetching ? 'spin' : ''} /> Atualizar</button>
            {s && (s.budget.paused
              ? <button className="btn btn-primary" onClick={togglePause} disabled={busy !== null}><CheckCircle2 size={14} /> Retomar automação</button>
              : <button className="btn btn-amber" onClick={togglePause} disabled={busy !== null}><Ban size={14} /> Pausar automação</button>)}
          </>
        }
      />

      {summary.isLoading ? <LoadingBlock label="Carregando financeiro…" /> : summary.isError ? <ErrorAlert error={summary.error} onRetry={() => summary.refetch()} /> : !s ? null : (
        <>
          {(s.budget.paused || s.budget.budgetExceeded || !s.budget.canStartRealProduction) && (
            <div className={`alert ${s.budget.paused ? 'alert-error' : 'alert-warn'} mb-16`}>
              <ShieldAlert size={17} />
              <div>
                <div className="flex items-center gap-8 wrap">
                  {s.budget.paused ? <Badge tone="red">Automação pausada {s.budget.pauseIsAuto ? 'automaticamente' : 'manualmente'}</Badge> : null}
                  {s.budget.budgetExceeded && <Badge tone="amber">Orçamento excedido</Badge>}
                  {!s.budget.canStartRealProduction && <Badge tone="amber">Produções reais bloqueadas</Badge>}
                </div>
                <div className="mt-4" style={{ fontSize: 12.5 }}>
                  {s.budget.pauseReason && <div><strong>Motivo da pausa:</strong> {s.budget.pauseReason}</div>}
                  {s.budget.blockReason && <div><strong>Bloqueio atual:</strong> {s.budget.blockReason}</div>}
                  <div className="mt-4">Ajuste limites, resuma a automação ou revise as configurações em <Link to="/configuracoes">Configurações</Link>.</div>
                </div>
              </div>
            </div>
          )}
          {!s.budget.paused && s.budget.canStartRealProduction && (
            <div className="alert alert-info mb-16" style={{ fontSize: 12.5 }}>
              <CheckCircle2 size={15} />
              <div>Automação ativa e dentro do orçamento — novas produções reais podem ser iniciadas (dentro dos limites). Produções reais hoje: {s.budget.productionsToday}{s.budget.dailyProductionLimit > 0 ? ` de ${s.budget.dailyProductionLimit}` : ' (sem limite diário)'}.</div>
            </div>
          )}

          <div className="grid grid-6 mb-16" style={{ gap: 12 }}>
            <StatCard label="Gasto real hoje" value={fmtUsd(s.costs.todayRealUsd)} icon={<CircleDollarSign size={15} />} tone={s.budget.dailyLimitUsd > 0 && s.budget.spentTodayUsd >= s.budget.dailyLimitUsd ? 'red' : 'green'} hint={s.budget.dailyLimitUsd > 0 ? `limite diário ${fmtUsd(s.budget.dailyLimitUsd)}` : 'sem limite diário'} />
            <StatCard label="Gasto real no mês" value={fmtUsd(s.costs.monthRealUsd)} icon={<Wallet size={15} />} tone={s.budget.monthlyLimitUsd > 0 && s.budget.spentThisMonthUsd >= s.budget.monthlyLimitUsd ? 'red' : 'green'} hint={s.budget.monthlyLimitUsd > 0 ? `limite mensal ${fmtUsd(s.budget.monthlyLimitUsd)}` : 'sem limite mensal'} />
            <StatCard label={`Gasto real (${s.windowDays} d)`} value={fmtUsd(s.costs.periodRealUsd)} icon={<TrendingUp size={15} />} tone="blue" hint={`${s.costs.periodRealCount} lançamento(s) real(is)`} />
            <StatCard label="Gasto real total" value={fmtUsd(s.costs.allTimeRealUsd)} icon={<Coins size={15} />} tone="violet" hint={`acumulado desde o início`} />
            <StatCard label="Custos [DEMO] no período" value={fmtUsd(s.costs.periodDemoUsd, true)} icon={<CircleDollarSign size={15} />} tone="amber" hint={`simulados · total ${fmtUsd(s.costs.allTimeDemoUsd, true)} · sem cobrança`} />
            <StatCard label="Receitas no período" value={s.revenues.byCurrency.length === 0 ? fmtMoney(0) : s.revenues.byCurrency.length === 1 ? fmtMoney(s.revenues.byCurrency[0].period, s.revenues.byCurrency[0].currency) : <span style={{ fontSize: 18 }}>{s.revenues.byCurrency.map((c) => fmtMoney(c.period, c.currency)).join(' + ')}</span>} icon={<CircleDollarSign size={15} />} tone="green" hint={`${s.revenues.periodCount} receita(s) registrada(s)`} />
          </div>

          <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 1.5fr) minmax(0, 1fr)', gap: 16 }}>
            <SectionCard
              title={<><TrendingUp size={15} className="text-green" /> Custos diários</>}
              subtitle={`Reais (US$) x simulados [DEMO] — últimos ${s.windowDays} dias`}
            >
              {chartDaily.length === 0 ? <EmptyState icon={<CircleDollarSign size={28} />} title="Sem custos no período" /> : (
                <div style={{ width: '100%', height: 240 }}>
                  <ResponsiveContainer>
                    <AreaChart data={chartDaily} margin={{ top: 6, right: 8, left: -10, bottom: 0 }}>
                      <defs>
                        <linearGradient id="finReal" x1="0" y1="0" x2="0" y2="1">
                          <stop offset="0%" stopColor="#2df598" stopOpacity={0.35} /><stop offset="100%" stopColor="#2df598" stopOpacity={0.02} />
                        </linearGradient>
                      </defs>
                      <CartesianGrid stroke="#13211d" vertical={false} />
                      <XAxis dataKey="label" tick={{ fill: '#88a39b', fontSize: 10.5 }} axisLine={{ stroke: '#1a2d28' }} tickLine={false} minTickGap={26} />
                      <YAxis tick={{ fill: '#88a39b', fontSize: 10.5 }} tickFormatter={(v: number) => `$${fmtCompact(v)}`} axisLine={false} tickLine={false} width={58} />
                      <Tooltip contentStyle={TOOLTIP} formatter={(value: any, name: any) => [fmtUsd(Number(value)), name === 'realUsd' ? 'Custo real (US$)' : 'Custo demo simulado (US$)']} />
                      <Area type="monotone" dataKey="demoUsd" stroke="#f7b955" strokeDasharray="4 3" strokeWidth={1.5} fill="transparent" name="demoUsd" />
                      <Area type="monotone" dataKey="realUsd" stroke="#2df598" strokeWidth={2} fill="url(#finReal)" name="realUsd" />
                    </AreaChart>
                  </ResponsiveContainer>
                </div>
              )}
              <div className="flex gap-12 mt-8 muted" style={{ fontSize: 11.5 }}>
                <span className="flex items-center gap-6"><span className="dot green" /> custo real (US$)</span>
                <span className="flex items-center gap-6"><span className="dot amber" /> custo simulado [DEMO] (tracejado)</span>
              </div>
            </SectionCard>

            <SectionCard title={<><ShieldAlert size={15} className="text-green" /> Orçamento e limites</>} subtitle="Definidos em Configurações">
              <div className="flex flex-col gap-14">
                <div>
                  <div className="flex items-center justify-between mb-4" style={{ fontSize: 12.5 }}>
                    <span>Limite diário</span>
                    <span className="mono">{fmtUsd(s.budget.spentTodayUsd)} / {s.budget.dailyLimitUsd > 0 ? fmtUsd(s.budget.dailyLimitUsd) : 'sem limite'}</span>
                  </div>
                  <div style={{ height: 8, borderRadius: 6, background: 'var(--panel-3)', overflow: 'hidden' }}>
                    <div style={{ height: '100%', width: s.budget.dailyLimitUsd > 0 ? `${Math.min(100, (s.budget.spentTodayUsd / s.budget.dailyLimitUsd) * 100)}%` : '0%', background: s.budget.dailyLimitUsd > 0 && s.budget.spentTodayUsd >= s.budget.dailyLimitUsd ? 'var(--red)' : 'var(--green)', borderRadius: 6 }} />
                  </div>
                </div>
                <div>
                  <div className="flex items-center justify-between mb-4" style={{ fontSize: 12.5 }}>
                    <span>Limite mensal</span>
                    <span className="mono">{fmtUsd(s.budget.spentThisMonthUsd)} / {s.budget.monthlyLimitUsd > 0 ? fmtUsd(s.budget.monthlyLimitUsd) : 'sem limite'}</span>
                  </div>
                  <div style={{ height: 8, borderRadius: 6, background: 'var(--panel-3)', overflow: 'hidden' }}>
                    <div style={{ height: '100%', width: s.budget.monthlyLimitUsd > 0 ? `${Math.min(100, (s.budget.spentThisMonthUsd / s.budget.monthlyLimitUsd) * 100)}%` : '0%', background: s.budget.monthlyLimitUsd > 0 && s.budget.spentThisMonthUsd >= s.budget.monthlyLimitUsd ? 'var(--red)' : 'var(--green)', borderRadius: 6 }} />
                  </div>
                </div>
                <div>
                  <div className="flex items-center justify-between mb-4" style={{ fontSize: 12.5 }}>
                    <span>Produções reais hoje</span>
                    <span className="mono">{s.budget.productionsToday} / {s.budget.dailyProductionLimit > 0 ? s.budget.dailyProductionLimit : 'sem limite'}</span>
                  </div>
                  <div style={{ height: 8, borderRadius: 6, background: 'var(--panel-3)', overflow: 'hidden' }}>
                    <div style={{ height: '100%', width: s.budget.dailyProductionLimit > 0 ? `${Math.min(100, (s.budget.productionsToday / s.budget.dailyProductionLimit) * 100)}%` : '0%', background: 'var(--blue)', borderRadius: 6 }} />
                  </div>
                </div>
                <div className="divider" style={{ margin: '2px 0' }} />
                <dl className="kv" style={{ fontSize: 12.5 }}>
                  <dt>Falhas consecutivas</dt><dd className="mono">{s.budget.consecutiveFailures} / {s.budget.autoPauseErrorThreshold} (pausa automática)</dd>
                  <dt>Automação</dt><dd>{s.budget.paused ? <Badge tone="red">pausada{s.budget.pauseIsAuto ? ' (automática)' : ''}</Badge> : <Badge tone="green">ativa</Badge>}</dd>
                  <dt>Produções reais</dt><dd>{s.budget.canStartRealProduction ? <Badge tone="green">permitidas</Badge> : <Badge tone="amber">bloqueadas</Badge>}</dd>
                </dl>
              </div>
            </SectionCard>
          </div>

          <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 1fr) minmax(0, 1fr) minmax(0, 1fr)', gap: 16 }}>
            <SectionCard title="Custos por categoria" subtitle={`Período de ${s.windowDays} dias · reais (US$)`}>
              {s.costs.byCategory.length === 0 ? <div className="muted" style={{ fontSize: 12.5 }}>Sem custos reais no período.</div> : (
                <div className="flex flex-col gap-8">
                  {s.costs.byCategory.map((c, i) => {
                    const max = Math.max(...s.costs.byCategory.map((x) => x.amountUsd), 0.000001);
                    return (
                      <div key={c.category}>
                        <div className="flex items-center justify-between" style={{ fontSize: 12.5, marginBottom: 4 }}>
                          <span style={{ fontWeight: 600 }}>{c.categoryLabel || c.category} <span className="dim">· {c.count}</span></span>
                          <span className="mono">{fmtUsd(c.amountUsd)}</span>
                        </div>
                        <div style={{ height: 7, borderRadius: 6, background: 'var(--panel-3)', overflow: 'hidden' }}>
                          <div style={{ height: '100%', width: `${Math.max(2, (c.amountUsd / max) * 100)}%`, background: PALETTE[i % PALETTE.length], borderRadius: 6 }} />
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}
            </SectionCard>
            <SectionCard title="Custos por provedor" subtitle={`Período de ${s.windowDays} dias · reais (US$)`} pad={false}>
              {s.costs.byProvider.length === 0 ? <div className="card-body muted" style={{ fontSize: 12.5 }}>Sem custos reais no período.</div> : (
                <div className="table-wrap">
                  <table className="tbl"><thead><tr><th>Provedor</th><th className="right">Chamadas</th><th className="right">Custo</th></tr></thead>
                    <tbody>{s.costs.byProvider.map((p) => <tr key={p.provider}><td className="mono" style={{ fontSize: 12 }}>{p.provider}</td><td className="right mono">{p.count}</td><td className="right mono">{fmtUsd(p.amountUsd)}</td></tr>)}</tbody>
                  </table>
                </div>
              )}
            </SectionCard>
            <SectionCard title="Receitas por fonte" subtitle={`Período de ${s.windowDays} dias`} pad={false}>
              {s.revenues.bySource.length === 0 ? <div className="card-body"><div className="muted" style={{ fontSize: 12.5 }}>Nenhuma receita registrada no período. {s.revenues.note}</div></div> : (
                <div className="table-wrap">
                  <table className="tbl"><thead><tr><th>Fonte</th><th>Moeda</th><th className="right">Qtd.</th><th className="right">Valor</th></tr></thead>
                    <tbody>{s.revenues.bySource.map((r, i) => <tr key={`${r.source}-${r.currency}-${i}`}><td>{r.sourceLabel || r.source}</td><td className="mono">{r.currency}</td><td className="right mono">{r.count}</td><td className="right mono">{fmtMoney(r.amount, r.currency)}</td></tr>)}</tbody>
                  </table>
                </div>
              )}
              {s.revenues.byCurrency.length > 0 && (
                <>
                  <div className="divider" style={{ margin: '10px 16px' }} />
                  <div className="card-body" style={{ paddingTop: 0 }}>
                    <div className="field-label mb-8">Totais por moeda (todas as receitas)</div>
                    <div className="flex gap-8 wrap">
                      {s.revenues.byCurrency.map((c) => (
                        <button key={c.currency} type="button" className="chip" onClick={() => { setRevCurrency(c.currency); setTab('revenues'); }} title="Ver receitas desta moeda">
                          {c.currency}: <strong>{fmtMoney(c.total, c.currency)}</strong> <span className="dim">({c.count})</span>
                        </button>
                      ))}
                    </div>
                    <div className="dim mt-8" style={{ fontSize: 11.5 }}>Moedas diferentes não são somadas automaticamente. Total no período (soma nominal): {fmtNumber(realTotalPeriod, 2)}.</div>
                  </div>
                </>
              )}
            </SectionCard>
          </div>

          <div className="card">
            <div style={{ padding: '8px 16px 0' }}>
              <Tabs
                active={tab}
                onChange={(t) => setTab(t as 'costs' | 'revenues')}
                tabs={[
                  { id: 'costs', label: <><Coins size={14} /> Lançamentos de custo</> },
                  { id: 'revenues', label: <><CircleDollarSign size={14} /> Receitas</>, count: s.revenues.periodCount },
                ]}
              />
            </div>

            {tab === 'costs' ? (
              <div className="card-body">
                <div className="filters mb-12">
                  <Field label="Buscar" className="grow">
                    <div style={{ position: 'relative', minWidth: 220 }}>
                      <Search size={14} style={{ position: 'absolute', left: 10, top: 9, color: 'var(--dim)' }} />
                      <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Descrição, provedor ou modelo…" value={costQ} onChange={(e) => setCostQ(e.target.value)} />
                    </div>
                  </Field>
                  <Field label="Categoria">
                    <select className="select select-sm" value={costCategory} onChange={(e) => setCostCategory(e.target.value)}>
                      <option value="">Todas</option>
                      {COST_CATEGORIES.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
                    </select>
                  </Field>
                  <Field label="Origem">
                    <select className="select select-sm" value={costOrigin} onChange={(e) => setCostOrigin(e.target.value)}>
                      <option value="">Reais e demo</option>
                      <option value="false">Somente reais</option>
                      <option value="true">Somente demo</option>
                    </select>
                  </Field>
                  <button className="btn btn-sm" onClick={() => costs.refetch()} disabled={costs.isFetching}><RefreshCw size={13} className={costs.isFetching ? 'spin' : ''} /> Atualizar</button>
                  {costs.data && (
                    <div className="flex gap-8 wrap muted" style={{ fontSize: 12, paddingBottom: 6 }}>
                      <Badge tone="green">real no filtro: {fmtUsd(costs.data.sumRealUsd)}</Badge>
                      <Badge tone="amber">demo no filtro: {fmtUsd(costs.data.sumDemoUsd, true)}</Badge>
                    </div>
                  )}
                </div>
                {costs.isLoading ? <LoadingBlock /> : costs.isError ? <ErrorAlert error={costs.error} onRetry={() => costs.refetch()} /> : !costs.data || costs.data.items.length === 0 ? (
                  <EmptyState icon={<Coins size={28} />} title="Nenhum custo encontrado" />
                ) : (
                  <>
                    <div className="table-wrap" style={{ border: '1px solid var(--line)', borderRadius: 10 }}>
                      <table className="tbl">
                        <thead><tr><th>Descrição</th><th>Categoria</th><th>Provedor / modelo</th><th className="right">Quantidade</th><th className="right">Custo unit.</th><th className="right">Valor (US$)</th><th>Produção</th><th className="right">Quando</th></tr></thead>
                        <tbody>
                          {costs.data.items.map((c) => (
                            <tr key={c.id}>
                              <td style={{ maxWidth: 300 }}><div className="cell-main" style={{ fontWeight: 600 }}>{c.description || '—'} {c.isDemo && <DemoBadge small />}</div><div className="cell-sub">{c.channelName || '—'}</div></td>
                              <td><Badge tone="gray">{c.categoryLabel || c.category}</Badge></td>
                              <td><span className="mono" style={{ fontSize: 12 }}>{c.provider}</span>{c.model && <div className="cell-sub">{c.model}</div>}</td>
                              <td className="right mono" style={{ fontSize: 12 }}>{fmtNumber(c.quantity, 2)} {c.unit}</td>
                              <td className="right mono" style={{ fontSize: 12 }}>{fmtUsd(c.unitCostUsd)}</td>
                              <td className="right mono" style={{ fontWeight: 700, color: c.isDemo ? 'var(--amber)' : 'var(--text)' }}>{c.isDemo ? `(${fmtUsd(c.amountUsd)})` : fmtUsd(c.amountUsd)}</td>
                              <td>{c.productionId ? <Link to={`/producao/${c.productionId}`} className="chip">{c.productionRef || c.productionId.slice(0, 8)}</Link> : <span className="dim">—</span>}</td>
                              <td className="right nowrap muted" style={{ fontSize: 12 }}>{fmtDateTime(c.createdAt)}</td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                    <Pagination page={costs.data.page} totalPages={costs.data.totalPages} total={costs.data.total} pageSize={costs.data.pageSize} onPage={setCostPage} />
                  </>
                )}
              </div>
            ) : (
              <div className="card-body">
                <div className="filters mb-12">
                  <Field label="Fonte">
                    <select className="select select-sm" value={revSource} onChange={(e) => setRevSource(e.target.value)}>
                      <option value="">Todas</option>
                      {REVENUE_SOURCES.map((r) => <option key={r.value} value={r.value}>{r.label}</option>)}
                    </select>
                  </Field>
                  <Field label="Moeda">
                    <select className="select select-sm" value={revCurrency} onChange={(e) => setRevCurrency(e.target.value)}>
                      <option value="">Todas</option>
                      {CURRENCIES.map((c) => <option key={c} value={c}>{c}</option>)}
                    </select>
                  </Field>
                  <Field label="Canal">
                    <select className="select select-sm" value={revChannel} onChange={(e) => setRevChannel(e.target.value)}>
                      <option value="">Todos</option>
                      {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                    </select>
                  </Field>
                  <div className="grow" />
                  <button className="btn btn-sm" onClick={() => revenues.refetch()} disabled={revenues.isFetching}><RefreshCw size={13} className={revenues.isFetching ? 'spin' : ''} /> Atualizar</button>
                  <button className="btn btn-sm btn-primary" onClick={() => setEditRevenue('new')}><Plus size={13} /> Nova receita</button>
                </div>
                <div className="alert alert-info mb-12" style={{ fontSize: 12.5 }}>
                  <CircleDollarSign size={15} />
                  <div>
                    Receitas são <strong>lançamentos manuais</strong> (AdSense, brand deals, afiliados etc.) — o NEXUS não estima nem fabrica valores de monetização. {s.revenues.note}
                  </div>
                </div>
                {revenues.isLoading ? <LoadingBlock /> : revenues.isError ? <ErrorAlert error={revenues.error} onRetry={() => revenues.refetch()} /> : !revenues.data || revenues.data.items.length === 0 ? (
                  <EmptyState icon={<CircleDollarSign size={28} />} title="Nenhuma receita registrada">
                    Registre manualmente valores efetivamente recebidos em “Nova receita”. Total no período: {fmtNumber(s.revenues.periodCount)} lançamento(s).
                  </EmptyState>
                ) : (
                  <>
                    <div className="table-wrap" style={{ border: '1px solid var(--line)', borderRadius: 10 }}>
                      <table className="tbl">
                        <thead><tr><th>Data</th><th>Fonte</th><th>Valor</th><th>Canal / vídeo</th><th>Plataforma</th><th>Descrição</th><th className="right">Ações</th></tr></thead>
                        <tbody>
                          {revenues.data.items.map((r) => (
                            <tr key={r.id}>
                              <td className="nowrap"><div className="mono" style={{ fontSize: 12 }}>{fmtDateTime(r.receivedAt)}</div><div className="cell-sub">criada {fmtRelative(r.createdAt)}</div></td>
                              <td><Badge tone="green">{r.sourceLabel || r.source}</Badge></td>
                              <td className="mono" style={{ fontWeight: 700, whiteSpace: 'nowrap' }}>{fmtMoney(r.amount, r.currency)}</td>
                              <td>{r.channelName || '—'}{r.videoId && <div className="cell-sub">{r.videoCode} · <Link to="/videos">{r.videoTitle || 'vídeo'}</Link></div>}</td>
                              <td>{r.platform ? (r.platformLabel || platformLabel(r.platform)) : <span className="dim">—</span>}</td>
                              <td style={{ maxWidth: 260 }}><div className="cell-sub" style={{ marginTop: 0, whiteSpace: 'normal' }}>{r.description || '—'}</div></td>
                              <td className="right nowrap">
                                <button className="btn btn-sm btn-ghost btn-icon" title="Editar receita" onClick={() => setEditRevenue(r)}><Pencil size={13} /></button>
                                <button className="btn btn-sm btn-ghost btn-icon" title="Excluir receita" onClick={() => removeRevenue(r)}><Trash2 size={13} /></button>
                              </td>
                            </tr>
                          ))}
                        </tbody>
                      </table>
                    </div>
                    <Pagination page={revenues.data.page} totalPages={revenues.data.totalPages} total={revenues.data.total} pageSize={revenues.data.pageSize} onPage={setRevPage} />
                  </>
                )}
              </div>
            )}
          </div>
        </>
      )}

      <RevenueModal
        revenue={editRevenue}
        channels={channels.data?.items ?? []}
        defaultCurrency={revCurrency || 'BRL'}
        onClose={() => setEditRevenue(null)}
        onSaved={(msg) => { toast.push('success', msg); refresh(); }}
        onError={(msg) => toast.push('error', msg)}
      />
    </>
  );
}

// ---------------------------------------------------------------------------------------
function RevenueModal({ revenue, channels, defaultCurrency, onClose, onSaved, onError }: {
  revenue: RevenueItem | 'new' | null; channels: Channel[]; defaultCurrency: string;
  onClose: () => void; onSaved: (msg: string) => void; onError: (msg: string) => void;
}) {
  const isNew = revenue === 'new';
  const existing = revenue && revenue !== 'new' ? revenue : null;
  const [channelId, setChannelId] = useState('');
  const [videoId, setVideoId] = useState('');
  const [platform, setPlatform] = useState('');
  const [source, setSource] = useState('AdSense');
  const [amount, setAmount] = useState('');
  const [currency, setCurrency] = useState('BRL');
  const [description, setDescription] = useState('');
  const [receivedAt, setReceivedAt] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!revenue) return;
    if (revenue === 'new') {
      setChannelId(''); setVideoId(''); setPlatform(''); setSource('AdSense'); setAmount(''); setCurrency(defaultCurrency || 'BRL');
      setDescription(''); setReceivedAt('');
    } else {
      setChannelId(revenue.channelId ?? ''); setVideoId(revenue.videoId ?? ''); setPlatform(revenue.platform ?? ''); setSource(revenue.source || 'Other');
      setAmount(String(revenue.amount)); setCurrency(revenue.currency || 'BRL'); setDescription(revenue.description ?? '');
      setReceivedAt(isoLocal(revenue.receivedAt));
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [revenue]);

  const videos = useQuery({
    queryKey: ['videos-lite', channelId],
    queryFn: () => api<Paged<VideoLite>>(`/videos?pageSize=100${channelId ? `&channelId=${channelId}` : ''}`),
    enabled: !!revenue,
  });

  if (!revenue) return null;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    const value = Number(amount.replace(',', '.'));
    if (!Number.isFinite(value) || value <= 0) { onError('Informe um valor de receita maior que zero.'); return; }
    if (!/^[A-Za-z]{3}$/.test(currency.trim())) { onError('Moeda inválida: use um código de 3 letras (ex.: BRL, USD).'); return; }
    const body: any = {
      channelId: channelId || null, videoId: videoId || null, platform: platform || null, source,
      amount: value, currency: currency.trim().toUpperCase(), description: description.trim(),
      receivedAt: receivedAt ? new Date(receivedAt).toISOString() : null,
    };
    setBusy(true);
    try {
      if (isNew) await api('/finance/revenues', { method: 'POST', body });
      else await api(`/finance/revenues/${existing!.id}`, { method: 'PUT', body });
      onSaved(isNew ? 'Receita registrada.' : 'Receita atualizada.');
      onClose();
    } catch (err) {
      onError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  const videoList = (videos.data?.items ?? []).filter((v) => !channelId || v.channelId === channelId);

  return (
    <Modal
      open={!!revenue}
      onClose={onClose}
      title={isNew ? <span className="flex items-center gap-8"><Plus size={16} className="text-green" /> Nova receita</span> : <span className="flex items-center gap-8"><Pencil size={15} className="text-green" /> Editar receita</span>}
      footer={
        <>
          <button className="btn" type="button" onClick={onClose}>Cancelar</button>
          <button className="btn btn-primary" type="submit" form="revenue-form" disabled={busy}>{busy ? <span className="spinner" /> : <CheckCircle2 size={14} />} {isNew ? 'Registrar receita' : 'Salvar alterações'}</button>
        </>
      }
    >
      <form id="revenue-form" onSubmit={submit} className="form-grid">
        <Field label="Fonte *">
          <select className="select" value={source} onChange={(e) => setSource(e.target.value)}>
            {REVENUE_SOURCES.map((r) => <option key={r.value} value={r.value}>{r.label}</option>)}
          </select>
        </Field>
        <Field label="Plataforma (opcional)">
          <select className="select" value={platform} onChange={(e) => setPlatform(e.target.value)}>
            <option value="">Não vinculada</option>
            {PLATFORM_OPTIONS.map((p) => <option key={p.value} value={p.value}>{p.label}</option>)}
          </select>
        </Field>
        <Field label="Valor *">
          <input className="input mono" inputMode="decimal" value={amount} onChange={(e) => setAmount(e.target.value)} required placeholder="0,00" />
        </Field>
        <Field label="Moeda *" hint="Código ISO de 3 letras. Valores em moedas diferentes não são somados.">
          <input className="input mono" value={currency} onChange={(e) => setCurrency(e.target.value.toUpperCase())} maxLength={3} required placeholder="BRL" />
        </Field>
        <Field label="Canal (opcional)">
          <select className="select" value={channelId} onChange={(e) => { setChannelId(e.target.value); setVideoId(''); }}>
            <option value="">Não vinculado</option>
            {channels.map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
          </select>
        </Field>
        <Field label="Vídeo (opcional)" hint="Apenas vídeos do canal selecionado.">
          <select className="select" value={videoId} onChange={(e) => setVideoId(e.target.value)} disabled={!channelId}>
            <option value="">{channelId ? 'Não vinculado' : 'Selecione um canal primeiro'}</option>
            {videoList.map((v) => <option key={v.id} value={v.id}>{v.code} · {v.title}</option>)}
          </select>
        </Field>
        <Field label="Data do recebimento" hint="Opcional. Se vazio, usa o momento atual.">
          <input className="input" type="datetime-local" value={receivedAt} onChange={(e) => setReceivedAt(e.target.value)} />
        </Field>
        <Field label="Descrição" className="span-2" hint="Máximo de 600 caracteres. Ex.: pagamento AdSense de novembro/2026.">
          <textarea className="textarea" rows={2} value={description} onChange={(e) => setDescription(e.target.value)} maxLength={600} style={{ minHeight: 62 }} />
        </Field>
      </form>
    </Modal>
  );
}

function isoLocal(value?: string | null): string {
  if (!value) return '';
  const d = new Date(value);
  if (Number.isNaN(d.getTime())) return '';
  const pad = (n: number) => String(n).padStart(2, '0');
  return `${d.getFullYear()}-${pad(d.getMonth() + 1)}-${pad(d.getDate())}T${pad(d.getHours())}:${pad(d.getMinutes())}`;
}
