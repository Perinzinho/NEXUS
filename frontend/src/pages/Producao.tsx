import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, ArrowLeft, Ban, CalendarClock, CheckCircle2, ChevronRight, CircleDollarSign, Clapperboard, Clock,
  Download, ExternalLink, FileText, Film, FlaskConical, Image as ImageIcon, ListChecks, Play, RefreshCw, RotateCcw,
  Search, Send, ShieldCheck, Sparkles, User, Volume2, XCircle,
} from 'lucide-react';
import { api, apiUrl, errorMessage, type Paged } from '../lib/api';
import {
  fmtBytes, fmtDateTime, fmtDuration, fmtMs, fmtNumber, fmtRelative, fmtSeconds, fmtUsd, isoToLocalInput, localInputToIso,
} from '../lib/format';
import {
  Badge, Card, CATEGORY_OPTIONS, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, Modal, PageHead, Pagination,
  ProgressBar, SectionCard, StatCard, StatusBadge, Tabs, categoryLabel, platformLabel, useToast,
} from '../components/ui';
import type { DashboardSummary } from '../components/Layout';

type Channel = { id: string; name: string; slug: string; isActive: boolean; autoPublish: boolean; targetDurationSeconds: number };
type ProductionItem = {
  id: string; referenceCode: string; channelId: string; channelName: string; topicId?: string | null; topicTitle?: string | null;
  topicCategory?: string | null; topicCategoryLabel?: string | null; status: string; statusLabel: string; progress: number;
  retryCount: number; maxRetries: number; remediationCount: number; isDemo: boolean; topicHint?: string | null; cancelRequested: boolean;
  errorMessage?: string | null; failedStep?: string | null; scheduledAt?: string | null; startedAt?: string | null; completedAt?: string | null;
  createdAt: string; updatedAt: string; video?: { id: string; code: string; qualityStatus: string; durationSeconds: number } | null;
  publicationsTotal: number; publicationsPublished: number; costUsd: number; source?: string;
};

const ACTIVE_STATUSES = ['Pending', 'Researching', 'ScriptGeneration', 'Storyboarding', 'AudioGeneration', 'VisualGeneration', 'Rendering', 'QualityCheck', 'ReadyToPublish', 'Publishing'];

// =====================================================================================
// Lista + formulário de nova produção
// =====================================================================================
export default function Producao() {
  const navigate = useNavigate();
  const qc = useQueryClient();
  const toast = useToast();

  const [status, setStatus] = useState('');
  const [isDemo, setIsDemo] = useState<string>('');
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [page, setPage] = useState(1);
  useEffect(() => { const t = window.setTimeout(() => { setQDebounced(q); setPage(1); }, 350); return () => window.clearTimeout(t); }, [q]);
  useEffect(() => { setPage(1); }, [status, isDemo]);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels') });
  const summary = useQuery({ queryKey: ['dashboard-summary'], queryFn: () => api<DashboardSummary>('/dashboard/summary') });

  const list = useQuery({
    queryKey: ['productions', { status, isDemo, q: qDebounced, page }],
    queryFn: () => api<Paged<ProductionItem>>(`/productions${buildQuery({ status, isDemo, q: qDebounced, page, pageSize: 15 })}`),
    refetchInterval: (query) => (query.state.data?.items?.some((i) => ACTIVE_STATUSES.includes(i.status)) ? 4000 : false),
  });

  // Formulário de nova produção
  const [channelId, setChannelId] = useState('');
  const [demo, setDemo] = useState(true);
  const [topicHint, setTopicHint] = useState('');
  const [categoryHint, setCategoryHint] = useState('');
  const [scheduleAt, setScheduleAt] = useState('');
  useEffect(() => {
    if (!channelId && channels.data?.items?.length) {
      const preferred = channels.data.items.find((c) => c.isActive) ?? channels.data.items[0];
      setChannelId(preferred.id);
    }
  }, [channels.data, channelId]);

  const sys = summary.data?.system;
  const realBlocked = !!sys && !sys.canStartRealProduction;
  const demoEnabled = sys?.demoEnabled ?? true;

  const start = useMutation({
    mutationFn: () => api<{ production: { id: string; referenceCode: string; statusLabel: string; isDemo: boolean }; deduplicated?: boolean }>('/productions', {
      method: 'POST',
      body: {
        channelId: channelId || null,
        isDemo: demo,
        topicHint: topicHint.trim() || null,
        categoryHint: categoryHint || null,
        scheduledAt: localInputToIso(scheduleAt),
        idempotencyKey: crypto.randomUUID(),
      },
    }),
    onSuccess: (res) => {
      toast.push('success', `${res.deduplicated ? 'Produção já existente' : 'Produção enfileirada'}: ${res.production.referenceCode} (${res.production.statusLabel}).`);
      qc.invalidateQueries({ queryKey: ['productions'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      navigate(`/producao/${res.production.id}`);
    },
    onError: (err) => toast.push('error', errorMessage(err)),
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (!channelId) { toast.push('error', 'Selecione um canal.'); return; }
    if (!demo && realBlocked) { toast.push('error', sys?.blockReason || 'Produção real bloqueada pelas regras de orçamento/pausa.'); return; }
    if (demo && !demoEnabled) { toast.push('error', 'O modo demonstração está desativado nas configurações.'); return; }
    start.mutate();
  };

  const activeChannel = channels.data?.items.find((c) => c.id === channelId);

  return (
    <>
      <PageHead
        title="Produção"
        desc="Inicie uma nova produção — real (com provedores configurados e orçamento controlado) ou demonstração ([DEMO], arquivos locais, custo zero) — e acompanhe o histórico."
        actions={<button className="btn" onClick={() => { list.refetch(); summary.refetch(); }} disabled={list.isFetching}><RefreshCw size={14} /> Atualizar</button>}
      />

      <Card accent className="mb-20">
        <form onSubmit={submit}>
          <div className="card-head">
            <div>
              <div className="card-title"><Sparkles size={15} className="text-green" /> Nova produção</div>
              <div className="card-sub">O pipeline executa pesquisa → roteiro → storyboard → narração → imagens → renderização → QC → publicação.</div>
            </div>
            <div className="seg">
              <button type="button" className={demo ? 'active green' : ''} onClick={() => setDemo(true)}><FlaskConical size={13} /> Demonstração [DEMO]</button>
              <button type="button" className={!demo ? 'active green' : ''} onClick={() => setDemo(false)}><Sparkles size={13} /> Real</button>
            </div>
          </div>
          <div className="card-body">
            <div className="form-grid" style={{ gridTemplateColumns: 'repeat(4, minmax(0, 1fr))' }}>
              <Field label="Canal">
                <select className="select" value={channelId} onChange={(e) => setChannelId(e.target.value)} required>
                  {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}{c.isActive ? '' : ' (inativo)'}</option>)}
                </select>
                {activeChannel && <span className="field-hint">auto-publicação {activeChannel.autoPublish ? 'ligada' : 'desligada'} · alvo {activeChannel.targetDurationSeconds}s</span>}
              </Field>
              <Field label="Pauta (opcional)" hint="Em branco: o Research Agent escolhe uma pauta adequada ao canal.">
                <input className="input" value={topicHint} onChange={(e) => setTopicHint(e.target.value)} maxLength={300} placeholder="Ex.: O mistério do Sinal Wow" />
              </Field>
              <Field label="Categoria (opcional)">
                <select className="select" value={categoryHint} onChange={(e) => setCategoryHint(e.target.value)}>
                  <option value="">Automática (pelo canal/pauta)</option>
                  {CATEGORY_OPTIONS.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
                </select>
              </Field>
              <Field label="Agendar início (opcional)" hint="Horário local; deixe vazio para começar agora.">
                <input className="input" type="datetime-local" value={scheduleAt} onChange={(e) => setScheduleAt(e.target.value)} />
              </Field>
            </div>

            {demo ? (
              <div className="alert alert-warn mt-16">
                <FlaskConical size={16} />
                <div>
                  <strong>Modo demonstração:</strong> usa provedores simulados locais (texto, voz sintética, imagens procedurais e publicação em <span className="mono">demo.nexus.local</span>). Tudo é marcado com <strong>[DEMO]</strong>, não há custo real e nenhuma métrica é inventada.
                  {!demoEnabled && <> <strong>Desativado nas configurações.</strong></>}
                </div>
              </div>
            ) : realBlocked ? (
              <div className="alert alert-error mt-16">
                <AlertTriangle size={16} />
                <div><strong>Produção real bloqueada:</strong> {sys?.blockReason || 'Automação pausada ou orçamento excedido.'} <Link to="/configuracoes">Abrir configurações</Link></div>
              </div>
            ) : (
              <div className="alert alert-info mt-16">
                <Sparkles size={16} />
                <div><strong>Modo real:</strong> consome os provedores externos configurados (LLM, TTS, imagens, busca) e registra custos estimados em USD. Sujeito a orçamento diário/mensal, limite diário de produções e pausa automática.</div>
              </div>
            )}

            <div className="flex items-center justify-between gap-12 mt-16 wrap">
              <div className="muted" style={{ fontSize: 12.5 }}>
                {summary.data && (
                  <>Hoje (reais): <strong>{summary.data.finance.productionsToday}</strong>{summary.data.finance.dailyProductionLimit > 0 ? ` / ${summary.data.finance.dailyProductionLimit}` : ''} produções · custo real hoje <strong>{fmtUsd(summary.data.finance.costTodayRealUsd)}</strong>{summary.data.finance.dailyLimitUsd > 0 ? ` de ${fmtUsd(summary.data.finance.dailyLimitUsd)}` : ''}</>
                )}
              </div>
              <button className="btn btn-primary btn-lg" type="submit" disabled={start.isPending || !channelId || (demo ? !demoEnabled : realBlocked)}>
                {start.isPending ? <span className="spinner" /> : <Play size={15} />} {demo ? 'Iniciar demonstração [DEMO]' : 'Iniciar produção real'}
              </button>
            </div>
          </div>
        </form>
      </Card>

      <SectionCard
        title={<><ListChecks size={15} className="text-green" /> Produções</>}
        subtitle={list.data ? `${list.data.total} produção(ões) registradas` : 'Histórico completo de produções'}
        actions={
          <div className="filters">
            <input className="input input-sm" style={{ width: 200 }} placeholder="Buscar referência ou pauta…" value={q} onChange={(e) => setQ(e.target.value)} />
            <select className="select select-sm" value={status} onChange={(e) => setStatus(e.target.value)}>
              <option value="">Todos os status</option>
              {['Pending', 'Researching', 'ScriptGeneration', 'Storyboarding', 'AudioGeneration', 'VisualGeneration', 'Rendering', 'QualityCheck', 'ReadyToPublish', 'Publishing', 'Published', 'Failed', 'Cancelled'].map((s) => <option key={s} value={s}>{statusLabel(s)}</option>)}
            </select>
            <select className="select select-sm" value={isDemo} onChange={(e) => setIsDemo(e.target.value)}>
              <option value="">Reais e demo</option>
              <option value="false">Somente reais</option>
              <option value="true">Somente demo</option>
            </select>
          </div>
        }
        pad={false}
      >
        {list.isLoading ? <LoadingBlock /> : list.isError ? <div className="card-body"><ErrorAlert error={list.error} onRetry={() => list.refetch()} /></div> : !list.data || list.data.items.length === 0 ? (
          <EmptyState icon={<Clapperboard size={30} />} title="Nenhuma produção encontrada">
            Ajuste os filtros ou inicie a primeira produção no formulário acima.
          </EmptyState>
        ) : (
          <>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr><th>Referência / pauta</th><th>Canal</th><th>Status</th><th style={{ width: 150 }}>Progresso</th><th>Vídeo</th><th>Publicações</th><th className="right">Custo</th><th className="right">Criada</th><th /></tr>
                </thead>
                <tbody>
                  {list.data.items.map((p) => (
                    <tr key={p.id} className="clickable" onClick={() => navigate(`/producao/${p.id}`)}>
                      <td>
                        <div className="cell-main">{p.referenceCode} {p.isDemo && <DemoBadge small />}</div>
                        <div className="cell-sub truncate" style={{ maxWidth: 300 }}>{p.topicTitle || p.topicHint || 'Pauta a definir pela pesquisa'}</div>
                      </td>
                      <td>{p.channelName}<div className="cell-sub">{p.topicCategoryLabel || categoryLabel(p.topicCategory) || '—'}</div></td>
                      <td>
                        <StatusBadge status={p.status} label={p.statusLabel} />
                        {p.status === 'Failed' && p.errorMessage && <div className="cell-sub truncate" style={{ maxWidth: 200, color: 'var(--red)' }} title={p.errorMessage}>{p.errorMessage}</div>}
                        {p.cancelRequested && p.status !== 'Cancelled' && <div className="cell-sub text-amber">cancelamento solicitado</div>}
                      </td>
                      <td>
                        <ProgressBar value={p.progress} striped={ACTIVE_STATUSES.includes(p.status)} tone={p.status === 'Failed' ? 'red' : undefined} />
                        <div className="cell-sub mono">{Math.round(p.progress)}%{p.retryCount > 0 ? ` · tentativa ${p.retryCount + 1}` : ''}</div>
                      </td>
                      <td>{p.video ? <span className="mono" style={{ fontSize: 11.5 }}>{p.video.code}<div className="cell-sub">{fmtDuration(p.video.durationSeconds)} · QC {p.video.qualityStatus === 'Passed' ? 'ok' : p.video.qualityStatus}</div></span> : <span className="dim">—</span>}</td>
                      <td>{p.publicationsTotal > 0 ? <Badge tone={p.publicationsPublished === p.publicationsTotal ? 'green' : 'amber'}>{p.publicationsPublished}/{p.publicationsTotal} publicadas</Badge> : <span className="dim">—</span>}</td>
                      <td className="right mono" style={{ fontSize: 12 }}>{fmtUsd(p.costUsd)}</td>
                      <td className="right nowrap muted">{fmtDateTime(p.createdAt)}</td>
                      <td className="right"><ChevronRight size={15} className="dim" /></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pagination page={list.data.page} totalPages={list.data.totalPages} total={list.data.total} pageSize={list.data.pageSize} onPage={setPage} />
          </>
        )}
      </SectionCard>
    </>
  );
}

function statusLabel(s: string) {
  return { Pending: 'Na fila', Researching: 'Pesquisando', ScriptGeneration: 'Gerando roteiro', Storyboarding: 'Criando storyboard', AudioGeneration: 'Gerando narração', VisualGeneration: 'Gerando imagens', Rendering: 'Renderizando vídeo', QualityCheck: 'Controle de qualidade', ReadyToPublish: 'Pronto para publicar', Publishing: 'Publicando', Published: 'Publicado', Failed: 'Falhou', Cancelled: 'Cancelado' }[s] ?? s;
}

function buildQuery(params: Record<string, unknown>) {
  const sp = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) { if (v !== undefined && v !== null && v !== '') sp.set(k, String(v)); }
  const s = sp.toString();
  return s ? `?${s}` : '';
}

// =====================================================================================
// Detalhe da produção
// =====================================================================================
export function ProducaoDetalhe() {
  const { id } = useParams();
  const qc = useQueryClient();
  const toast = useToast();
  const [tab, setTab] = useState('research');
  const [publishOpen, setPublishOpen] = useState(false);
  const [publishAt, setPublishAt] = useState('');
  const [busyAction, setBusyAction] = useState<string | null>(null);

  const q = useQuery({
    queryKey: ['production', id],
    queryFn: () => api<any>(`/productions/${id}`),
    enabled: !!id,
    refetchInterval: (query) => {
      const st = query.state.data?.production?.status;
      return st && !['Published', 'Failed', 'Cancelled'].includes(st) ? 2500 : 15000;
    },
  });

  const invalidate = () => {
    qc.invalidateQueries({ queryKey: ['production', id] });
    qc.invalidateQueries({ queryKey: ['productions'] });
    qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
    qc.invalidateQueries({ queryKey: ['fila'] });
  };

  const act = async (key: string, fn: () => Promise<any>, okMsg?: string) => {
    setBusyAction(key);
    try {
      const res = await fn();
      toast.push('success', okMsg || res?.message || 'Operação concluída.');
      invalidate();
      return res;
    } catch (err) {
      toast.push('error', errorMessage(err));
      return null;
    } finally {
      setBusyAction(null);
    }
  };

  if (q.isLoading) return <LoadingBlock label="Carregando produção…" />;
  if (q.isError) return <ErrorAlert error={q.error} onRetry={() => q.refetch()} />;
  const d = q.data;
  const p = d.production;
  const v = d.video;
  const script = d.script;
  const research = d.research;
  const qr = v?.qualityReport;

  return (
    <>
      <div className="flex items-center gap-8 mb-12">
        <Link to="/producao" className="btn btn-sm btn-ghost"><ArrowLeft size={14} /> Produção</Link>
        <Link to="/fila" className="btn btn-sm btn-ghost">Fila de vídeos</Link>
      </div>

      <PageHead
        title={<>{p.referenceCode} {p.isDemo && <DemoBadge />}</>}
        desc={<>{p.topicTitle || p.topicHint || 'Pauta a definir pela pesquisa'} · canal <strong>{p.channelName}</strong> {p.topicCategoryLabel ? `· ${p.topicCategoryLabel}` : ''}</>}
        actions={
          <>
            <StatusBadge status={p.status} label={p.statusLabel} />
            <button className="btn btn-sm" onClick={() => q.refetch()} disabled={q.isFetching}><RefreshCw size={13} /> Atualizar</button>
            {!p.isTerminal && p.status !== 'Cancelled' && !p.cancelRequested && (
              <button className="btn btn-sm btn-danger" disabled={busyAction === 'cancel'} onClick={() => {
                if (!window.confirm('Cancelar esta produção? A etapa atual será interrompida e a produção não será publicada.')) return;
                act('cancel', () => api(`/productions/${p.id}/cancel`, { method: 'POST' }));
              }}><Ban size={13} /> Cancelar</button>
            )}
            {p.status === 'Failed' && (
              <button className="btn btn-sm btn-primary" disabled={busyAction === 'retry'} onClick={() => act('retry', () => api(`/productions/${p.id}/retry`, { method: 'POST' }), 'Produção reenfileirada.')}>
                <RotateCcw size={13} /> Tentar novamente
              </button>
            )}
            {p.status === 'ReadyToPublish' && (
              <button className="btn btn-sm btn-primary" onClick={() => { setPublishAt(isoToLocalInput(new Date(Date.now() + 10 * 60000).toISOString())); setPublishOpen(true); }}>
                <Send size={13} /> Publicar / agendar
              </button>
            )}
          </>
        }
      />

      {p.cancelRequested && !['Cancelled', 'Failed', 'Published'].includes(p.status) && (
        <div className="alert alert-warn mb-16"><Clock size={16} /><div>Cancelamento solicitado pelo operador — a produção será interrompida na próxima verificação do pipeline (alguns segundos).</div></div>
      )}
      {p.status === 'Failed' && (
        <div className="alert alert-error mb-16">
          <XCircle size={17} />
          <div className="grow">
            <strong>Falha na etapa {p.failedStep || 'desconhecida'}:</strong> {p.errorMessage || 'Erro não informado.'}
            <div className="mt-4" style={{ fontSize: 12.5 }}>Tentativas: {p.retryCount} de {p.maxRetries} · Você pode reenfileirar manualmente em “Tentar novamente”.</div>
          </div>
        </div>
      )}
      {p.status === 'ReadyToPublish' && (
        <div className="alert alert-success mb-16"><CheckCircle2 size={16} /><div>Vídeo aprovado no controle de qualidade e pronto para publicar. {p.isDemo ? 'Produção demo publica em URLs simuladas (demo.nexus.local).' : 'Produção real usa as contas conectadas ao canal; se a auto-publicação estiver desligada, publique manualmente.'}</div></div>
      )}

      <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 1.35fr) minmax(0, 1fr)' }}>
        <div className="flex flex-col gap-16">
          <SectionCard title={<><ListChecks size={15} className="text-green" /> Pipeline</>} subtitle={`Progresso ${Math.round(p.progress)}% · etapa anterior: ${p.previousStatus || '—'}`}>
            <ProgressBar value={p.progress} striped={!p.isTerminal} tone={p.status === 'Failed' ? 'red' : undefined} />
            <div className="pipeline-steps mt-16">
              {d.steps.map((s: any, idx: number) => (
                <div key={s.status} className={`pstep ${s.state === 'done' ? 'done' : s.state === 'current' ? 'current' : s.state === 'failed' ? 'failed' : ''}`}>
                  <div className="pstep-dot">{s.state === 'done' ? <CheckCircle2 size={14} /> : s.state === 'failed' ? <XCircle size={14} /> : idx + 1}</div>
                  <div className="pstep-label">{s.label}</div>
                  <div className="pstep-state">{s.state === 'done' ? 'concluído' : s.state === 'current' ? 'em andamento' : s.state === 'failed' ? 'falhou' : s.state === 'cancelled' ? 'cancelado' : 'aguardando'}</div>
                </div>
              ))}
            </div>
          </SectionCard>

          <SectionCard
            title={<><Film size={15} className="text-green" /> Vídeo</>}
            subtitle={v ? `${v.code} · ${v.width}×${v.height} · ${v.fps} fps · ${fmtDuration(v.durationSeconds)} · ${fmtBytes(v.fileSizeBytes)}` : 'O vídeo é gerado na etapa de renderização.'}
            actions={v ? (
              <>
                <a className="btn btn-sm" href={apiUrl(v.downloadUrl)} download><Download size={13} /> Baixar MP4</a>
                <Link className="btn btn-sm btn-ghost" to="/videos"><ExternalLink size={13} /> Biblioteca</Link>
              </>
            ) : undefined}
          >
            {!v ? (
              <EmptyState icon={<Film size={28} />} title="Vídeo ainda não renderizado">
                {p.status === 'Failed' ? 'Reenfileire a produção para tentar novamente a partir da etapa que falhou.' : 'Acompanhe o progresso acima — o worker atualiza esta página automaticamente.'}
              </EmptyState>
            ) : (
              <div className="grid" style={{ gridTemplateColumns: 'minmax(0, 300px) minmax(0, 1fr)', gap: 18 }}>
                <div>
                  <video className="video-frame" style={{ maxHeight: 520, aspectRatio: '9 / 16', width: '100%', objectFit: 'contain' }} controls preload="metadata" src={apiUrl(v.streamUrl)} poster={script?.scenes?.[0]?.image ? apiUrl(script.scenes[0].image.url) : undefined} />
                </div>
                <div className="flex flex-col gap-12">
                  <div>
                    <div className="field-label">Título</div>
                    <div style={{ fontWeight: 700, fontSize: 15 }}>{v.title} {v.isDemo && <DemoBadge small />}</div>
                  </div>
                  <div>
                    <div className="field-label">Descrição</div>
                    <div className="muted" style={{ fontSize: 12.5, whiteSpace: 'pre-wrap' }}>{v.description || '—'}</div>
                  </div>
                  <div className="grid grid-3" style={{ gap: 8 }}>
                    <div className="reco" style={{ padding: '9px 11px' }}><div className="stat-label">Qualidade</div><div style={{ fontWeight: 700 }}><StatusBadge status={v.qualityStatus} label={v.qualityStatus === 'Passed' ? 'Aprovado' : v.qualityStatus === 'Failed' ? 'Reprovado' : 'Pendente'} /></div><div className="cell-sub">nota {v.qualityScore}/100</div></div>
                    <div className="reco" style={{ padding: '9px 11px' }}><div className="stat-label">Duração</div><div style={{ fontWeight: 700 }}>{fmtDuration(v.durationSeconds)}</div><div className="cell-sub">{fmtSeconds(v.durationSeconds)}</div></div>
                    <div className="reco" style={{ padding: '9px 11px' }}><div className="stat-label">Arquivo</div><div style={{ fontWeight: 700 }}>{fmtBytes(v.fileSizeBytes)}</div><div className="cell-sub">versão {v.version}</div></div>
                  </div>
                  {qr && (
                    <div>
                      <div className="field-label flex items-center gap-6"><ShieldCheck size={14} className="text-green" /> Relatório de controle de qualidade</div>
                      <div className="muted mt-4" style={{ fontSize: 12.5 }}>{qr.summary} · avaliado em {fmtDateTime(qr.evaluatedAt)}</div>
                      <div className="mt-8 flex flex-col gap-6">
                        {(qr.checks ?? []).map((c: any) => (
                          <div key={c.id} className="flex items-start gap-8" style={{ fontSize: 12.5 }}>
                            {c.passed ? <CheckCircle2 size={14} className="text-green" style={{ marginTop: 2, flex: 'none' }} /> : <XCircle size={14} className="text-red" style={{ marginTop: 2, flex: 'none' }} />}
                            <div><strong>{c.title}</strong> <span className="muted">— {c.detail}</span> {c.passed ? null : <Badge tone="red">{c.severity}</Badge>}</div>
                          </div>
                        ))}
                      </div>
                    </div>
                  )}
                </div>
              </div>
            )}
          </SectionCard>
        </div>

        <div className="flex flex-col gap-16">
          <SectionCard title={<><Clapperboard size={15} className="text-green" /> Resumo</>}>
            <dl className="kv">
              <dt>ID</dt><dd className="mono" style={{ fontSize: 11.5 }}>{p.id}</dd>
              <dt>Canal</dt><dd>{p.channelName} <span className="dim">({p.channelSlug})</span></dd>
              <dt>Categoria</dt><dd>{p.topicCategoryLabel || '—'}</dd>
              <dt>Modo</dt><dd>{p.isDemo ? <DemoBadge small /> : <Badge tone="green">Real</Badge>}</dd>
              <dt>Criada</dt><dd>{fmtDateTime(p.createdAt)} <span className="dim">({fmtRelative(p.createdAt)})</span></dd>
              <dt>Agendada para</dt><dd>{p.scheduledAt ? fmtDateTime(p.scheduledAt) : '—'}</dd>
              <dt>Início</dt><dd>{p.startedAt ? fmtDateTime(p.startedAt) : '—'}</dd>
              <dt>Conclusão</dt><dd>{p.completedAt ? fmtDateTime(p.completedAt) : '—'}</dd>
              <dt>Último sinal</dt><dd>{p.lastHeartbeatAt ? fmtRelative(p.lastHeartbeatAt) : '—'}</dd>
              <dt>Tentativas</dt><dd>{p.retryCount} de {p.maxRetries} · correções de QC: {p.remediationCount}</dd>
              {p.idempotencyKey && <><dt>Chave idempotente</dt><dd className="mono" style={{ fontSize: 11 }}>{p.idempotencyKey}</dd></>}
            </dl>
          </SectionCard>

          <SectionCard title={<><CircleDollarSign size={15} className="text-green" /> Custos</>} subtitle={p.isDemo ? 'Valores de demonstração são simulados e não geram cobrança.' : 'Custos estimados a partir dos preços configurados por variável de ambiente.'}>
            <div className="grid grid-3" style={{ gap: 8 }}>
              <div><div className="stat-label">Total</div><div style={{ fontSize: 18, fontWeight: 800 }}>{fmtUsd(d.costs.totalUsd)}</div></div>
              <div><div className="stat-label">Reais</div><div style={{ fontSize: 18, fontWeight: 800 }}>{fmtUsd(d.costs.realUsd)}</div></div>
              <div><div className="stat-label">Demo</div><div style={{ fontSize: 18, fontWeight: 800 }} className="text-amber">{fmtUsd(d.costs.demoUsd)}</div></div>
            </div>
            {d.costs.items.length > 0 && (
              <div className="mt-12 flex flex-col gap-6">
                {d.costs.items.slice(0, 8).map((c: any) => (
                  <div key={c.id} className="flex items-start justify-between gap-8" style={{ fontSize: 12 }}>
                    <div className="grow"><strong>{c.provider}</strong> <span className="dim">· {c.category}</span><div className="cell-sub">{c.description}</div></div>
                    <div className="right nowrap mono">{fmtUsd(c.amountUsd)}{c.isDemo && <div><DemoBadge small /></div>}</div>
                  </div>
                ))}
                <Link to="/financeiro" className="btn btn-sm btn-ghost" style={{ alignSelf: 'flex-start' }}>Ver todos os custos <ChevronRight size={13} /></Link>
              </div>
            )}
          </SectionCard>

          <SectionCard title={<><Send size={15} className="text-green" /> Publicações</>} subtitle={`${d.publications.length} publicação(ões) para este vídeo`} pad={false}>
            {d.publications.length === 0 ? (
              <div className="card-body muted" style={{ fontSize: 12.5 }}>Nenhuma publicação criada ainda. {p.status === 'ReadyToPublish' ? 'Use “Publicar / agendar”.' : 'Ao concluir com auto-publicação (ou manualmente), as publicações aparecem aqui.'}</div>
            ) : (
              <div className="table-wrap">
                <table className="tbl">
                  <thead><tr><th>Plataforma</th><th>Status</th><th>Link</th><th /></tr></thead>
                  <tbody>
                    {d.publications.map((pub: any) => (
                      <tr key={pub.id}>
                        <td><strong>{pub.platformLabel}</strong> {pub.isDemo && <DemoBadge small />}<div className="cell-sub">tentativas {pub.attempts}/{pub.maxAttempts}{pub.nextRetryAt ? ` · próxima ${fmtRelative(pub.nextRetryAt)}` : ''}</div></td>
                        <td>
                          <StatusBadge status={pub.status} label={pub.statusLabel} />
                          {pub.errorMessage && <div className="cell-sub" style={{ color: 'var(--red)', maxWidth: 220, whiteSpace: 'normal' }}>{pub.errorMessage}</div>}
                        </td>
                        <td>{pub.externalUrl ? <a href={pub.externalUrl} target="_blank" rel="noreferrer" className="mono" style={{ fontSize: 11.5, wordBreak: 'break-all' }}>{pub.externalUrl} <ExternalLink size={11} /></a> : <span className="dim">—</span>}
                          {pub.publishedAt && <div className="cell-sub">{fmtDateTime(pub.publishedAt)}</div>}
                        </td>
                        <td className="right">
                          {pub.status === 'Failed' && (
                            <button className="btn btn-sm btn-amber" disabled={busyAction === `pub-${pub.id}`} onClick={() => act(`pub-${pub.id}`, () => api(`/publications/${pub.id}/retry`, { method: 'POST', body: { extraAttempts: 1 } }))}>
                              <RotateCcw size={12} /> Tentar
                            </button>
                          )}
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
          </SectionCard>
        </div>
      </div>

      <Card>
        <div style={{ padding: '8px 16px 0' }}>
          <Tabs
            active={tab}
            onChange={setTab}
            tabs={[
              { id: 'research', label: 'Pesquisa e fontes', count: research?.sources?.length ?? 0 },
              { id: 'script', label: 'Roteiro e cenas', count: script?.scenes?.length ?? 0 },
              { id: 'executions', label: 'Execuções dos agentes', count: d.executions.length },
              { id: 'logs', label: 'Logs', count: d.logs.length },
            ]}
          />
        </div>
        <div className="card-body">
          {tab === 'research' && <ResearchPanel research={research} />}
          {tab === 'script' && <ScriptPanel script={script} />}
          {tab === 'executions' && <ExecutionsTable executions={d.executions} />}
          {tab === 'logs' && <ProductionLogs logs={d.logs} />}
        </div>
      </Card>

      <Modal
        open={publishOpen}
        onClose={() => setPublishOpen(false)}
        title="Publicar produção"
        footer={
          <>
            <button className="btn" onClick={() => setPublishOpen(false)}>Fechar</button>
            <button className="btn btn-primary" disabled={busyAction === 'publish'} onClick={async () => {
              const res = await act('publish', () => api(`/productions/${p.id}/publish`, { method: 'POST', body: { scheduledAt: localInputToIso(publishAt) } }));
              if (res) setPublishOpen(false);
            }}><Send size={14} /> Confirmar publicação</button>
          </>
        }
      >
        <p className="muted" style={{ fontSize: 13 }}>
          {p.isDemo
            ? 'Produção [DEMO]: serão criadas publicações simuladas para YouTube Shorts, Instagram Reels e TikTok em demo.nexus.local (sem custo e sem envio real).'
            : 'Produção real: serão usadas as contas conectadas ao canal. Para publicar no futuro, informe data/hora abaixo; o worker de publicação respeitará o agendamento.'}
        </p>
        <Field label="Agendar para (opcional)" hint="Horário local. Deixe como está para agendar em ~10 minutos, ou limpe e confirme para publicar imediatamente." className="mt-16">
          <input className="input" type="datetime-local" value={publishAt} onChange={(e) => setPublishAt(e.target.value)} />
        </Field>
        <div className="mt-12"><button className="btn btn-sm btn-ghost" onClick={() => setPublishAt('')}>Limpar (publicar agora)</button></div>
      </Modal>
    </>
  );
}

export function ResearchPanel({ research }: { research: any }) {
  if (!research) return <EmptyState icon={<Search size={28} />} title="Pesquisa ainda não realizada">A pesquisa é gerada na primeira etapa do pipeline.</EmptyState>;
  const groups: { key: string; label: string; tone: 'green' | 'blue' | 'violet' | 'amber' }[] = [
    { key: 'Fact', label: 'Fatos verificáveis', tone: 'green' },
    { key: 'Hypothesis', label: 'Hipóteses', tone: 'blue' },
    { key: 'Legend', label: 'Lendas e tradições', tone: 'violet' },
    { key: 'Speculation', label: 'Especulação (não afirmar como fato)', tone: 'amber' },
  ];
  return (
    <div className="grid" style={{ gridTemplateColumns: 'minmax(0, 1.2fr) minmax(0, 1fr)', gap: 20 }}>
      <div>
        <div className="flex items-center gap-8 wrap mb-12">
          <Badge tone={research.reliabilityScore >= 60 ? 'green' : research.reliabilityScore >= 20 ? 'amber' : 'red'}>Confiabilidade {research.reliabilityScore}/100</Badge>
          <StatusBadge status={research.status} label={research.status === 'Approved' ? 'Aprovada' : research.status === 'Rejected' ? 'Rejeitada' : research.status} />
          {research.isDemo && <DemoBadge />}
          <span className="muted" style={{ fontSize: 12 }}>busca: {research.searchProvider} · síntese: {research.synthesisProvider}</span>
        </div>
        <div className="field-label mb-8">Resumo da pesquisa</div>
        <p style={{ fontSize: 13.5, lineHeight: 1.65, whiteSpace: 'pre-wrap' }}>{research.summary || '—'}</p>
        {research.query && <div className="mt-12 cell-sub">Consulta de busca: <span className="mono">{research.query}</span></div>}
        <div className="divider" />
        <div className="field-label mb-8">Alegações classificadas ({research.claims?.length ?? 0})</div>
        {groups.map((g) => {
          const list = (research.claims ?? []).filter((c: any) => c.kind === g.key);
          if (list.length === 0) return null;
          return (
            <div key={g.key} className="mb-12">
              <div className="flex items-center gap-8 mb-6"><Badge tone={g.tone}>{g.label}</Badge><span className="dim" style={{ fontSize: 11.5 }}>{list.length}</span></div>
              {list.map((c: any, i: number) => (
                <div key={i} className={`claim ${g.key.toLowerCase()}`}>
                  {c.text}
                  {c.sourceUrl && <div className="mt-4" style={{ fontSize: 11.5 }}><a href={c.sourceUrl} target="_blank" rel="noreferrer" className="mono" style={{ wordBreak: 'break-all' }}>{c.sourceUrl}</a></div>}
                </div>
              ))}
            </div>
          );
        })}
        {(research.claims?.length ?? 0) === 0 && <div className="muted">Nenhuma alegação registrada.</div>}
      </div>
      <div>
        <div className="field-label mb-8">Fontes ({research.sources?.length ?? 0})</div>
        {(research.sources ?? []).length === 0 && <div className="alert alert-warn"><AlertTriangle size={15} /><div>Nenhuma fonte registrada. O NEXUS não inventa fontes: sem fontes verificáveis a confiabilidade fica baixa e a pauta pode não ser aprovada.</div></div>}
        {(research.sources ?? []).map((s: any) => (
          <div key={s.id} className="source-item">
            <div className="grow">
              <a href={s.url} target="_blank" rel="noreferrer" style={{ fontWeight: 600, fontSize: 13 }}>{s.title} <ExternalLink size={11} /></a>
              <div className="cell-sub">{s.publisher || '—'} · {s.kind} · {s.publishedAt ? fmtDateTime(s.publishedAt) : 'sem data'}</div>
              <div className="code-line" style={{ wordBreak: 'break-all' }}>{s.url}</div>
              {s.notes && <div className="cell-sub mt-4">{s.notes}</div>}
            </div>
            <Badge tone={s.reliability === 'High' ? 'green' : s.reliability === 'Medium' ? 'amber' : 'gray'}>{s.reliabilityLabel}</Badge>
          </div>
        ))}
      </div>
    </div>
  );
}

export function ScriptPanel({ script }: { script: any }) {
  if (!script) return <EmptyState icon={<FileText size={28} />} title="Roteiro ainda não gerado">O roteiro é criado após a pesquisa, na etapa “Gerando roteiro”.</EmptyState>;
  return (
    <div>
      <div className="flex items-center gap-8 wrap mb-12">
        <StatusBadge status={script.status} label={script.status === 'Used' ? 'Usado em produção' : script.status === 'Approved' ? 'Aprovado' : script.status === 'Rejected' ? 'Rejeitado' : 'Rascunho'} />
        {script.isDemo && <DemoBadge />}
        <span className="muted" style={{ fontSize: 12 }}>v{script.CurrentVersion} · {script.LlmProvider}/{script.Model} · duração estimada {fmtDuration(script.EstimatedDurationSeconds)}</span>
        <Link to={`/roteiros/${script.Id}`} className="btn btn-sm btn-ghost"><FileText size={13} /> Editar roteiro</Link>
      </div>
      <div className="grid grid-2" style={{ gap: 18 }}>
        <div>
          <div className="field-label">Título</div>
          <div style={{ fontWeight: 700, fontSize: 15, marginBottom: 10 }}>{script.Title}</div>
          <div className="field-label">Gancho</div>
          <p style={{ fontSize: 13.5, marginBottom: 10 }}>{script.Hook}</p>
          <div className="field-label">Narração</div>
          <p className="pre" style={{ maxHeight: 240 }}>{script.Narration}</p>
        </div>
        <div>
          <div className="field-label">Descrição</div>
          <p style={{ fontSize: 13, whiteSpace: 'pre-wrap', marginBottom: 10 }}>{script.Description}</p>
          <div className="flex wrap gap-6 mb-12">{(script.hashtags ?? []).map((h: string) => <span className="chip" key={h}>#{h}</span>)}</div>
          <div className="field-label mb-8">Cenas ({script.scenes?.length ?? 0})</div>
          <div className="flex flex-col gap-8">
            {(script.scenes ?? []).map((s: any) => (
              <div key={s.Id} className="flex gap-10" style={{ padding: '8px 0', borderBottom: '1px solid var(--line-soft)' }}>
                {s.image ? <img src={apiUrl(s.image.url)} alt={`Cena ${s.Number}`} style={{ width: 54, height: 96, objectFit: 'cover', borderRadius: 7, border: '1px solid var(--line)', flex: 'none' }} loading="lazy" />
                  : <div style={{ width: 54, height: 96, borderRadius: 7, background: '#08110f', border: '1px solid var(--line)', display: 'grid', placeItems: 'center', flex: 'none' }}><ImageIcon size={16} className="dim" /></div>}
                <div className="grow">
                  <div className="scene-num">CENA {String(s.Number).padStart(2, '0')} · {fmtDuration(s.DurationSeconds)} · {s.StartSeconds?.toFixed?.(1)}s → {s.EndSeconds?.toFixed?.(1)}s</div>
                  <div style={{ fontWeight: 600, fontSize: 12.5, marginTop: 2 }}>{s.NarrationExcerpt}</div>
                  <div className="cell-sub">{s.VisualDescription}</div>
                  <div className="cell-sub">Movimento: {s.CameraMovement || '—'} · Transição: {s.Transition || '—'}</div>
                  {s.narration && (
                    <audio controls preload="none" src={apiUrl(s.narration.url)} style={{ width: '100%', height: 30, marginTop: 4 }} />
                  )}
                </div>
              </div>
            ))}
          </div>
        </div>
      </div>
    </div>
  );
}

export function ExecutionsTable({ executions }: { executions: any[] }) {
  if (!executions || executions.length === 0) return <EmptyState icon={<Sparkles size={26} />} title="Nenhuma execução de agente registrada" />;
  return (
    <div className="table-wrap">
      <table className="tbl">
        <thead><tr><th>Agente</th><th>Status</th><th>Entrada</th><th>Saída</th><th className="right">Tokens</th><th className="right">Custo</th><th className="right">Duração</th><th className="right">Início</th></tr></thead>
        <tbody>
          {executions.map((e: any) => (
            <tr key={e.Id ?? e.id}>
              <td><span className="cell-main">{e.agentName}</span><div className="cell-sub">tentativa {e.attempt}</div></td>
              <td><StatusBadge status={e.status} label={e.status === 'Succeeded' ? 'Concluído' : e.status === 'Failed' ? 'Falhou' : e.status === 'TimedOut' ? 'Tempo esgotado' : e.status === 'Running' ? 'Executando' : 'Cancelado'} />{e.errorMessage && <div className="cell-sub" style={{ color: 'var(--red)', maxWidth: 200, whiteSpace: 'normal' }}>{e.errorMessage}</div>}</td>
              <td style={{ maxWidth: 220 }}><div className="cell-sub" style={{ color: 'var(--text-2)' }}>{e.inputSummary || '—'}</div></td>
              <td style={{ maxWidth: 260 }}><div className="cell-sub" style={{ color: 'var(--text-2)' }}>{e.outputSummary || '—'}</div></td>
              <td className="right mono" style={{ fontSize: 11.5 }}>{e.tokensIn + e.tokensOut > 0 ? `${fmtNumber(e.tokensIn)} / ${fmtNumber(e.tokensOut)}` : '—'}</td>
              <td className="right mono" style={{ fontSize: 11.5 }}>{e.costUsd > 0 ? fmtUsd(e.costUsd) : '—'}</td>
              <td className="right mono" style={{ fontSize: 11.5 }}>{fmtMs(e.durationMs)}</td>
              <td className="right nowrap muted" style={{ fontSize: 12 }}>{fmtDateTime(e.startedAt)}</td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );
}

export function ProductionLogs({ logs }: { logs: any[] }) {
  if (!logs || logs.length === 0) return <EmptyState icon={<ListChecks size={26} />} title="Nenhum log registrado para esta produção" />;
  return (
    <div>
      {logs.map((l: any) => (
        <div className="log-line" key={l.id} style={{ gridTemplateColumns: '120px 76px 90px 1fr' }}>
          <span className="log-time">{fmtDateTime(l.timestamp)}</span>
          <Badge tone={l.level === 'Error' || l.level === 'Critical' ? 'red' : l.level === 'Warning' ? 'amber' : 'gray'}>{l.level}</Badge>
          <span className="log-cat">{l.category}</span>
          <span style={{ color: l.level === 'Error' || l.level === 'Critical' ? '#ff9aa3' : l.level === 'Warning' ? '#ffd48a' : 'var(--text-2)' }}>{l.message}</span>
        </div>
      ))}
    </div>
  );
}
