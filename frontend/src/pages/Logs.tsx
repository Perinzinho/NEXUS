import { useEffect, useMemo, useState } from 'react';
import { Link, useSearchParams } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  Activity, AlertOctagon, AlertTriangle, ChevronDown, ChevronRight, Clock, Copy, Filter, Info, RefreshCw, ScrollText, Search,
  ShieldAlert, X,
} from 'lucide-react';
import { api, type Paged } from '../lib/api';
import { fmtDateTime, fmtRelative, fmtTime } from '../lib/format';
import {
  Badge, EmptyState, ErrorAlert, Field, LoadingBlock, PageHead, Pagination, SectionCard, useToast, type Tone,
} from '../components/ui';

type LogItem = {
  id: string; timestamp: string; level: string; levelLabel: string; category: string; message: string; detailsJson: string | null;
  productionId: string | null; productionRef: string | null; agentExecutionId: string | null; correlationId: string | null;
};
type Facets = {
  categories: string[]; levels: string[];
  counts: { level: string; count: number }[];
  errors24h: number; lastTimestamp: string | null;
};
type LogsResponse = Paged<LogItem> & { facets: Facets };

const LEVELS: { value: string; label: string; tone: Tone }[] = [
  { value: 'Critical', label: 'Crítico', tone: 'red' },
  { value: 'Error', label: 'Erro', tone: 'red' },
  { value: 'Warning', label: 'Aviso', tone: 'amber' },
  { value: 'Information', label: 'Informação', tone: 'blue' },
  { value: 'Debug', label: 'Depuração', tone: 'gray' },
  { value: 'Trace', label: 'Rastreamento', tone: 'gray' },
];

const PERIODS = [
  { value: '', label: 'Todo o período' }, { value: '1h', label: 'Última hora' }, { value: '6h', label: 'Últimas 6 horas' },
  { value: '24h', label: 'Últimas 24 horas' }, { value: '7d', label: 'Últimos 7 dias' }, { value: '30d', label: 'Últimos 30 dias' },
];

const CATEGORY_LABEL: Record<string, string> = {
  Auth: 'Autenticação', Pipeline: 'Pipeline', Research: 'Pesquisa', Script: 'Roteiro', Storyboard: 'Storyboard', Voice: 'Voz',
  Visual: 'Imagens', Render: 'Renderização', QC: 'Controle de qualidade', Publishing: 'Publicação', Analytics: 'Analytics',
  Finance: 'Financeiro', Settings: 'Configurações', Scheduler: 'Agendador', Workers: 'Workers', System: 'Sistema',
  Topics: 'Pautas', Channels: 'Canais', Agents: 'Agentes', Accounts: 'Contas', OAuth: 'OAuth', Publications: 'Publicações',
};

function levelTone(level: string): Tone { return LEVELS.find((l) => l.value === level)?.tone ?? 'gray'; }
function levelLabel(level: string, fallback?: string) { return fallback || LEVELS.find((l) => l.value === level)?.label || level; }
function levelIcon(level: string) {
  if (level === 'Critical') return <AlertOctagon size={13} />;
  if (level === 'Error') return <ShieldAlert size={13} />;
  if (level === 'Warning') return <AlertTriangle size={13} />;
  if (level === 'Information') return <Info size={13} />;
  return <Activity size={13} />;
}
function fromForPeriod(period: string): string | null {
  if (!period) return null;
  const now = Date.now();
  const ms: Record<string, number> = { '1h': 3600e3, '6h': 6 * 3600e3, '24h': 24 * 3600e3, '7d': 7 * 86400e3, '30d': 30 * 86400e3 };
  return new Date(now - (ms[period] ?? 0)).toISOString();
}
function prettyJson(raw: string): string {
  try { return JSON.stringify(JSON.parse(raw), null, 2); } catch { return raw; }
}

export default function Logs() {
  const [searchParams] = useSearchParams();
  const toast = useToast();
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [level, setLevel] = useState('');
  const [category, setCategory] = useState('');
  const [period, setPeriod] = useState('');
  const [page, setPage] = useState(1);
  const [live, setLive] = useState(true);
  const [expanded, setExpanded] = useState<Set<string>>(new Set());
  const productionId = searchParams.get('productionId') ?? '';

  useEffect(() => { const t = window.setTimeout(() => { setQDebounced(q); setPage(1); }, 350); return () => window.clearTimeout(t); }, [q]);
  useEffect(() => { setPage(1); }, [level, category, period, productionId]);

  const params = useMemo(() => {
    const sp = new URLSearchParams();
    if (level) sp.set('level', level);
    if (category) sp.set('category', category);
    if (qDebounced.trim()) sp.set('q', qDebounced.trim());
    if (productionId) sp.set('productionId', productionId);
    const from = fromForPeriod(period);
    if (from) sp.set('from', from);
    sp.set('page', String(page));
    sp.set('pageSize', '30');
    return sp.toString();
  }, [level, category, qDebounced, productionId, period, page]);

  const logs = useQuery({
    queryKey: ['logs', params],
    queryFn: () => api<LogsResponse>(`/logs?${params}`),
    refetchInterval: live ? 5000 : false,
    placeholderData: (prev) => prev,
  });

  const facets = logs.data?.facets;
  const items = logs.data?.items ?? [];
  const hasFilters = !!(q || level || category || period || productionId);

  const toggle = (id: string) => setExpanded((prev) => {
    const next = new Set(prev);
    if (next.has(id)) next.delete(id); else next.add(id);
    return next;
  });
  const expandAll = () => setExpanded((prev) => prev.size >= items.length ? new Set() : new Set(items.map((i) => i.id)));
  const clearFilters = () => { setQ(''); setQDebounced(''); setLevel(''); setCategory(''); setPeriod(''); };

  const copyText = async (text: string, what: string) => {
    try { await navigator.clipboard.writeText(text); toast.push('success', `${what} copiado.`); }
    catch { toast.push('error', 'Não foi possível copiar para a área de transferência.'); }
  };

  const totalCounts = useMemo(() => {
    const map: Record<string, number> = {};
    for (const c of facets?.counts ?? []) map[c.level] = c.count;
    return map;
  }, [facets]);

  const gridCols = '112px 118px 128px minmax(0, 1fr)';

  return (
    <>
      <PageHead
        title="Logs e monitoramento"
        desc="Trilha de auditoria de todo o sistema: autenticação, pipeline de produção, agentes, publicação, custos, configurações e workers. Atualização ao vivo a cada 5 segundos."
        actions={
          <>
            <button className={`btn ${live ? 'btn-primary' : ''}`} onClick={() => setLive((v) => !v)} title="Ativar/desativar atualização automática">
              <span className={`dot ${live ? 'green' : ''}`} /> {live ? 'Ao vivo' : 'Pausado'}
            </button>
            <button className="btn" onClick={() => logs.refetch()} disabled={logs.isFetching}><RefreshCw size={14} className={logs.isFetching ? 'spin' : ''} /> Atualizar</button>
          </>
        }
      />

      <div className="grid grid-5 mb-16" style={{ gap: 12 }}>
        <div className="card card-pad" style={{ padding: '12px 14px' }}>
          <div className="stat-label">Total de registros</div>
          <div style={{ fontWeight: 800, fontSize: 22, marginTop: 6 }}>{logs.data ? logs.data.total.toLocaleString('pt-BR') : '—'}</div>
          <div className="cell-sub" style={{ marginTop: 2 }}>{hasFilters ? 'com os filtros atuais' : 'todos os logs'}</div>
        </div>
        <div className="card card-pad" style={{ padding: '12px 14px' }}>
          <div className="stat-label">Erros e críticos (24 h)</div>
          <div style={{ fontWeight: 800, fontSize: 22, marginTop: 6 }} className={(facets?.errors24h ?? 0) > 0 ? 'text-red' : 'text-green'}>{facets ? facets.errors24h : '—'}</div>
          <div className="cell-sub" style={{ marginTop: 2 }}>níveis Error + Critical</div>
        </div>
        <div className="card card-pad" style={{ padding: '12px 14px' }}>
          <div className="stat-label">Avisos</div>
          <div style={{ fontWeight: 800, fontSize: 22, marginTop: 6 }} className="text-amber">{facets ? (totalCounts['Warning'] ?? 0) : '—'}</div>
          <div className="cell-sub" style={{ marginTop: 2 }}>nível Warning</div>
        </div>
        <div className="card card-pad" style={{ padding: '12px 14px' }}>
          <div className="stat-label">Erros</div>
          <div style={{ fontWeight: 800, fontSize: 22, marginTop: 6 }} className={(totalCounts['Error'] ?? 0) > 0 ? 'text-red' : ''}>{facets ? (totalCounts['Error'] ?? 0) : '—'}</div>
          <div className="cell-sub" style={{ marginTop: 2 }}>nível Error</div>
        </div>
        <div className="card card-pad" style={{ padding: '12px 14px' }}>
          <div className="stat-label">Último registro</div>
          <div style={{ fontWeight: 800, fontSize: 15, marginTop: 10 }}>{facets?.lastTimestamp ? fmtRelative(facets.lastTimestamp) : '—'}</div>
          <div className="cell-sub" style={{ marginTop: 2 }}>{facets?.lastTimestamp ? fmtDateTime(facets.lastTimestamp) : 'sem registros'}</div>
        </div>
      </div>

      {productionId && (
        <div className="alert alert-info mb-12" style={{ fontSize: 12.5 }}>
          <Filter size={15} />
          <div className="flex items-center gap-8 wrap">Filtrando por produção <span className="mono">{productionId}</span><Link to={`/producao/${productionId}`} className="chip">Abrir produção</Link><Link to="/logs" className="chip">Remover filtro</Link></div>
        </div>
      )}

      <SectionCard
        title={<><ScrollText size={15} className="text-green" /> Registros do sistema</>}
        subtitle="Clique em uma linha para ver detalhes técnicos (JSON), correlação e vínculos. A busca textual encontra mensagens e IDs de correlação (referência da produção)."
        pad={false}
        actions={<button className="btn btn-sm btn-ghost" onClick={expandAll}>{expanded.size >= items.length && items.length > 0 ? 'Recolher tudo' : 'Expandir tudo'}</button>}
      >
        <div className="card-body" style={{ paddingBottom: 12, borderBottom: '1px solid var(--line-soft)' }}>
          <div className="filters">
            <Field label="Buscar" className="grow">
              <div style={{ position: 'relative', minWidth: 240 }}>
                <Search size={14} style={{ position: 'absolute', left: 10, top: 9, color: 'var(--dim)' }} />
                <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Mensagem ou referência (ex.: PRD-20261218)…" value={q} onChange={(e) => setQ(e.target.value)} />
              </div>
            </Field>
            <Field label="Nível">
              <select className="select select-sm" value={level} onChange={(e) => setLevel(e.target.value)}>
                <option value="">Todos</option>
                {LEVELS.map((l) => <option key={l.value} value={l.value}>{l.label}{totalCounts[l.value] ? ` (${totalCounts[l.value]})` : ''}</option>)}
              </select>
            </Field>
            <Field label="Categoria">
              <select className="select select-sm" value={category} onChange={(e) => setCategory(e.target.value)}>
                <option value="">Todas</option>
                {(facets?.categories ?? []).map((c) => <option key={c} value={c}>{CATEGORY_LABEL[c] ?? c} ({c})</option>)}
              </select>
            </Field>
            <Field label="Período">
              <select className="select select-sm" value={period} onChange={(e) => setPeriod(e.target.value)}>
                {PERIODS.map((p) => <option key={p.value} value={p.value}>{p.label}</option>)}
              </select>
            </Field>
            {hasFilters && <button className="btn btn-sm btn-ghost" onClick={clearFilters}><X size={13} /> Limpar filtros</button>}
          </div>
        </div>

        <div className="card-body" style={{ paddingTop: 4, paddingBottom: 8, minHeight: 200 }}>
          {logs.isLoading ? <LoadingBlock label="Carregando logs…" /> : logs.isError ? <ErrorAlert error={logs.error} onRetry={() => logs.refetch()} /> : items.length === 0 ? (
            <EmptyState icon={<ScrollText size={30} />} title="Nenhum registro encontrado">
              {hasFilters ? 'Nenhum log corresponde aos filtros selecionados. Tente ampliar o período ou limpar os filtros.' : 'Ainda não há logs registrados. As ações do sistema e do pipeline aparecerão aqui.'}
            </EmptyState>
          ) : (
            <>
              <div className="log-line" style={{ gridTemplateColumns: gridCols, borderBottom: '1px solid var(--line)', paddingBottom: 8 }}>
                <span className="field-label" style={{ fontSize: 10.5 }}>Quando</span>
                <span className="field-label" style={{ fontSize: 10.5 }}>Nível</span>
                <span className="field-label" style={{ fontSize: 10.5 }}>Categoria</span>
                <span className="field-label" style={{ fontSize: 10.5 }}>Mensagem</span>
              </div>
              {items.map((l) => {
                const isOpen = expanded.has(l.id);
                const tone = levelTone(l.level);
                return (
                  <div key={l.id} style={{ borderBottom: '1px solid var(--line-soft)' }}>
                    <div
                      className="log-line"
                      style={{ gridTemplateColumns: gridCols, cursor: 'pointer', alignItems: 'start', padding: '9px 0' }}
                      onClick={() => toggle(l.id)}
                      role="button"
                      tabIndex={0}
                      onKeyDown={(e) => { if (e.key === 'Enter' || e.key === ' ') { e.preventDefault(); toggle(l.id); } }}
                    >
                      <div className="log-time" title={fmtDateTime(l.timestamp)}>
                        <div style={{ color: 'var(--text-2)' }}>{fmtTime(l.timestamp)}</div>
                        <div style={{ fontSize: 10 }}>{fmtDateTime(l.timestamp).split(' ')[0]}</div>
                      </div>
                      <div className={`log-lvl`}>
                        <Badge tone={tone}>{levelIcon(l.level)} {levelLabel(l.level, l.levelLabel)}</Badge>
                      </div>
                      <div className="log-cat" title={l.category}>{CATEGORY_LABEL[l.category] ?? l.category}</div>
                      <div style={{ minWidth: 0 }}>
                        <div style={{ display: 'flex', gap: 8, alignItems: 'flex-start' }}>
                          <span style={{ color: 'var(--dim)', marginTop: 2, flex: 'none' }}>{isOpen ? <ChevronDown size={13} /> : <ChevronRight size={13} />}</span>
                          <div style={{ minWidth: 0, flex: 1 }}>
                            <div style={{ color: l.level === 'Error' || l.level === 'Critical' ? '#ffb3bb' : 'var(--text-2)', whiteSpace: 'pre-wrap', wordBreak: 'break-word', lineHeight: 1.5 }}>{l.message}</div>
                            <div className="flex gap-6 wrap mt-4">
                              {l.productionId && <Link to={`/producao/${l.productionId}`} className="chip" onClick={(e) => e.stopPropagation()}>produção {l.productionRef || l.productionId.slice(0, 8)}</Link>}
                              {l.correlationId && <span className="chip mono" title="ID de correlação">{l.correlationId}</span>}
                              {l.agentExecutionId && <span className="chip mono" title="Execução de agente">exec {l.agentExecutionId.slice(0, 8)}</span>}
                              {l.detailsJson && <span className="chip">detalhes</span>}
                            </div>
                          </div>
                        </div>
                      </div>
                    </div>
                    {isOpen && (
                      <div style={{ margin: '0 0 12px 130px', padding: '10px 12px', borderRadius: 9, border: '1px solid var(--line)', background: 'var(--panel-2)' }}>
                        <dl className="kv" style={{ fontSize: 12, marginBottom: l.detailsJson ? 10 : 0 }}>
                          <dt>ID</dt><dd className="mono" style={{ fontSize: 11 }}>{l.id}</dd>
                          <dt>Timestamp (UTC)</dt><dd className="mono" style={{ fontSize: 11 }}>{l.timestamp}</dd>
                          <dt>Local</dt><dd>{fmtDateTime(l.timestamp)}</dd>
                          <dt>Categoria</dt><dd><span className="mono">{l.category}</span> · {CATEGORY_LABEL[l.category] ?? '—'}</dd>
                          <dt>Nível</dt><dd><span className="mono">{l.level}</span> · {levelLabel(l.level, l.levelLabel)}</dd>
                          {l.productionId && <><dt>Produção</dt><dd><Link to={`/producao/${l.productionId}`}>{l.productionRef || l.productionId}</Link></dd></>}
                          {l.agentExecutionId && <><dt>Execução do agente</dt><dd className="mono" style={{ fontSize: 11 }}>{l.agentExecutionId}</dd></>}
                          {l.correlationId && (
                            <>
                              <dt>Correlação</dt>
                              <dd className="flex items-center gap-6 wrap"><span className="mono" style={{ fontSize: 11 }}>{l.correlationId}</span><button className="btn btn-sm btn-ghost" onClick={() => copyText(l.correlationId!, 'ID de correlação')}><Copy size={11} /> Copiar</button><button className="btn btn-sm btn-ghost" onClick={() => { setQ(l.correlationId!); setQDebounced(l.correlationId!); setPage(1); }}><Filter size={11} /> Filtrar por correlação</button></dd>
                            </>
                          )}
                        </dl>
                        {l.detailsJson && (
                          <>
                            <div className="flex items-center justify-between mb-4">
                              <span className="field-label" style={{ fontSize: 10.5 }}>Detalhes técnicos</span>
                              <button className="btn btn-sm btn-ghost" onClick={() => copyText(l.detailsJson!, 'JSON de detalhes')}><Copy size={11} /> Copiar JSON</button>
                            </div>
                            <pre style={{ margin: 0, padding: 10, borderRadius: 8, background: '#050a09', border: '1px solid var(--line-soft)', fontSize: 11.5, fontFamily: 'var(--mono)', color: 'var(--text-2)', overflowX: 'auto', maxHeight: 320 }}>{prettyJson(l.detailsJson)}</pre>
                          </>
                        )}
                      </div>
                    )}
                  </div>
                );
              })}
              <div className="flex items-center justify-between gap-8 mt-12 wrap">
                <span className="muted flex items-center gap-6" style={{ fontSize: 12 }}>
                  <Clock size={12} /> {live ? 'Atualizando automaticamente a cada 5 s.' : 'Atualização automática pausada.'} Mostrando {items.length} de {logs.data?.total ?? 0} registro(s).
                </span>
              </div>
              {logs.data && logs.data.totalPages > 1 && (
                <div style={{ margin: '0 -16px -8px' }}>
                  <div style={{ padding: '8px 16px', borderTop: '1px solid var(--line-soft)' }}>
                    <Pagination page={logs.data.page} totalPages={logs.data.totalPages} total={logs.data.total} pageSize={logs.data.pageSize} onPage={setPage} />
                  </div>
                </div>
              )}
            </>
          )}
        </div>
      </SectionCard>
    </>
  );
}
