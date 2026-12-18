import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Area, AreaChart, Bar, BarChart, CartesianGrid, Cell, ResponsiveContainer, Tooltip, XAxis, YAxis,
} from 'recharts';
import {
  AlertTriangle, BarChart3, BookOpenCheck, CheckCircle2, Clock, ExternalLink, Eye, Heart, Lightbulb, MessageCircle, RefreshCw,
  Send, Share2, Sparkles, ThumbsUp, TrendingUp, Users, X,
} from 'lucide-react';
import { api, errorMessage } from '../lib/api';
import { fmtCompact, fmtDateTime, fmtNumber, fmtPercent, fmtRelative } from '../lib/format';
import {
  Badge, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, PageHead, SectionCard, StatCard, categoryLabel, platformLabel, useToast,
} from '../components/ui';

type Channel = { id: string; name: string };
type Totals = { views: number; likes: number; comments: number; shares: number; followersGained: number; engagementRate: number; avgViewsPerPublication: number };
type ByPlatform = { platform: string; platformLabel: string; publications: number; views: number; likes: number; comments: number; shares: number; engagementRate: number };
type ByCategory = { category: string; categoryLabel: string; publications: number; views: number; engagementRate: number };
type TopVideo = {
  videoId: string; videoCode: string; title: string; categoryLabel: string; channelName: string; platform: string; platformLabel: string;
  externalUrl: string | null; capturedAt: string; views: number; likes: number; comments: number; shares: number; saves: number | null;
  retentionRate: number | null; engagementRate: number;
};
type SeriesPoint = { date: string; views: number; likes: number; comments: number; shares: number; publications: number };
type Overview = {
  windowDays: number; from: string; to: string; hasData: boolean; note: string; realPublications: number; realPublishedInWindow: number;
  demoPublications: number; publicationsWithMetrics: number; metricsSnapshots: number; lastCollectedAt: string | null;
  recommendationsActive: number; totals: Totals; byPlatform: ByPlatform[]; byCategory: ByCategory[]; topVideos: TopVideo[]; series: SeriesPoint[];
};
type Recommendation = { id: string; channelId: string | null; title: string; body: string; basis: string; source: string; sourceLabel: string; isDismissed: boolean; createdAt: string };

const DAY_OPTIONS = [7, 14, 30, 90];
const PLATFORM_COLORS = ['#2df598', '#5cb8ff', '#b393ff', '#f7b955', '#4fe3e0', '#ff6675'];
const CHART_TOOLTIP = {
  background: '#0b1412', border: '1px solid #26433c', borderRadius: 10, fontSize: 12, color: '#e8f4f0',
  labelStyle: { color: '#88a39b', fontSize: 11 },
};

function sp(params: Record<string, unknown>) {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') q.set(k, String(v));
  const s = q.toString();
  return s ? `?${s}` : '';
}

export default function Analytics() {
  const qc = useQueryClient();
  const toast = useToast();
  const [days, setDays] = useState(30);
  const [channelId, setChannelId] = useState('');
  const [showDismissed, setShowDismissed] = useState(false);
  const [busy, setBusy] = useState<string | null>(null);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels') });
  const overview = useQuery({
    queryKey: ['analytics-overview', { days, channelId }],
    queryFn: () => api<Overview>(`/analytics/overview${sp({ days, channelId })}`),
    refetchInterval: 30000,
  });
  const recs = useQuery({
    queryKey: ['recommendations', { showDismissed }],
    queryFn: () => api<{ items: Recommendation[]; note: string }>(`/analytics/recommendations${sp({ includeDismissed: showDismissed ? 'true' : undefined })}`),
  });

  const invalidate = () => {
    qc.invalidateQueries({ queryKey: ['analytics-overview'] });
    qc.invalidateQueries({ queryKey: ['recommendations'] });
    qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
  };

  const act = async (key: string, fn: () => Promise<any>, after?: (res: any) => void) => {
    setBusy(key);
    try {
      const res = await fn();
      after?.(res);
      invalidate();
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setBusy(null);
    }
  };

  const collect = () => act('collect', () => api<any>('/analytics/collect', { method: 'POST' }), (res) => {
    const errors = res.errors ? ` Erros: ${res.errors}.` : '';
    toast.push(res.errors > 0 ? 'info' : 'success', `${res.message} Verificadas ${res.publicationsChecked} publicação(ões), salvas ${res.metricsSaved} métrica(s), ${res.skippedDemo} demo ignorada(s).${errors}`);
  });

  const generate = (includeLlm: boolean) => act('generate', () => api<any>('/analytics/recommendations/generate', { method: 'POST', body: { includeLlm } }), (res) => {
    toast.push(res.generated > 0 ? 'success' : 'info', res.message);
  });

  const dismiss = (id: string) => act(`dismiss-${id}`, () => api(`/analytics/recommendations/${id}/dismiss`, { method: 'POST' }), (res) => toast.push('success', res.message));

  const o = overview.data;
  const hasReal = !!o && o.publicationsWithMetrics > 0;
  const platformColor = useMemo(() => {
    const map: Record<string, string> = {};
    (o?.byPlatform ?? []).forEach((p, i) => { map[p.platform] = PLATFORM_COLORS[i % PLATFORM_COLORS.length]; });
    return map;
  }, [o?.byPlatform]);

  return (
    <>
      <PageHead
        title="Analytics"
        desc="Métricas reais coletadas pelas APIs oficiais das plataformas, séries temporais, desempenho por plataforma e categoria, e recomendações baseadas exclusivamente em dados reais."
        actions={
          <>
            <button className="btn" onClick={() => { overview.refetch(); recs.refetch(); }} disabled={overview.isFetching}><RefreshCw size={14} className={overview.isFetching ? 'spin' : ''} /> Atualizar</button>
            <button className="btn" onClick={collect} disabled={busy !== null}>{busy === 'collect' ? <span className="spinner" /> : <BookOpenCheck size={14} />} Coletar métricas agora</button>
            <button className="btn btn-primary" onClick={() => generate(false)} disabled={busy !== null}>{busy === 'generate' ? <span className="spinner" /> : <Lightbulb size={14} />} Gerar recomendações</button>
          </>
        }
      />

      <SectionCard className="mb-16" pad={false}>
        <div className="card-body" style={{ paddingBottom: 12 }}>
          <div className="filters">
            <Field label="Janela de análise">
              <select className="select select-sm" value={days} onChange={(e) => setDays(Number(e.target.value))}>
                {DAY_OPTIONS.map((d) => <option key={d} value={d}>Últimos {d} dias</option>)}
              </select>
            </Field>
            <Field label="Canal">
              <select className="select select-sm" value={channelId} onChange={(e) => setChannelId(e.target.value)}>
                <option value="">Todos os canais</option>
                {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
              </select>
            </Field>
            <div className="grow" />
            {o && (
              <div className="flex gap-12 wrap muted" style={{ fontSize: 12, paddingBottom: 6 }}>
                <span>Período: <strong style={{ color: 'var(--text-2)' }}>{fmtDateTime(o.from)} → {fmtDateTime(o.to)}</strong></span>
                <span>Última coleta: <strong style={{ color: 'var(--text-2)' }}>{o.lastCollectedAt ? fmtRelative(o.lastCollectedAt) : 'nunca'}</strong></span>
              </div>
            )}
          </div>
        </div>
      </SectionCard>

      {overview.isLoading ? <LoadingBlock label="Carregando analytics…" /> : overview.isError ? <ErrorAlert error={overview.error} onRetry={() => overview.refetch()} /> : !o ? null : (
        <>
          {!hasReal && (
            <div className="alert alert-warn mb-16">
              <AlertTriangle size={17} />
              <div>
                <strong>Sem métricas reais coletadas neste período.</strong> {o.note}
                <div className="mt-4" style={{ fontSize: 12.5 }}>
                  Publicações reais: {o.realPublications} · publicações [DEMO] no período: {o.demoPublications} (métricas de demonstração não são coletadas nem exibidas como reais). Conecte contas oficiais em <Link to="/canais">Canais e redes sociais</Link> e publique para começar a coletar.
                </div>
              </div>
            </div>
          )}
          {hasReal && o.demoPublications > 0 && (
            <div className="alert alert-info mb-16" style={{ fontSize: 12.5 }}>
              <Sparkles size={15} />
              <div>{o.demoPublications} publicação(ões) [DEMO] no período foram ignoradas na coleta. Os números abaixo consideram somente {o.publicationsWithMetrics} publicação(ões) real(is) com métricas ({o.metricsSnapshots} snapshot(s)).</div>
            </div>
          )}

          <div className="grid grid-6 mb-16" style={{ gap: 12 }}>
            <StatCard label="Visualizações" value={fmtCompact(o.totals.views)} icon={<Eye size={15} />} tone="green" hint={`média ${fmtCompact(o.totals.avgViewsPerPublication)}/publicação`} />
            <StatCard label="Curtidas" value={fmtCompact(o.totals.likes)} icon={<Heart size={15} />} tone="red" hint="total das publicações com métricas" />
            <StatCard label="Comentários" value={fmtCompact(o.totals.comments)} icon={<MessageCircle size={15} />} tone="blue" hint="total" />
            <StatCard label="Compartilhamentos" value={fmtCompact(o.totals.shares)} icon={<Share2 size={15} />} tone="violet" hint="total" />
            <StatCard label="Engajamento" value={fmtPercent(o.totals.engagementRate)} icon={<TrendingUp size={15} />} tone="amber" hint="(curtidas+comentários+compart.) / views" />
            <StatCard label="Seguidores ganhos" value={o.totals.followersGained > 0 ? `+${fmtNumber(o.totals.followersGained)}` : fmtNumber(o.totals.followersGained)} icon={<Users size={15} />} tone="blue" hint="quando a plataforma informa" />
          </div>

          <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 1.6fr) minmax(0, 1fr)', gap: 16 }}>
            <SectionCard
              title={<><TrendingUp size={15} className="text-green" /> Evolução diária</>}
              subtitle={`Visualizações, curtidas e comentários por dia · ${o.windowDays} dias`}
            >
              {o.series.length === 0 ? (
                <EmptyState icon={<BarChart3 size={28} />} title="Sem série temporal">Não há métricas reais coletadas neste período.</EmptyState>
              ) : (
                <div style={{ width: '100%', height: 260 }}>
                  <ResponsiveContainer>
                    <AreaChart data={o.series} margin={{ top: 6, right: 8, left: -14, bottom: 0 }}>
                      <defs>
                        <linearGradient id="gViews" x1="0" y1="0" x2="0" y2="1">
                          <stop offset="0%" stopColor="#2df598" stopOpacity={0.35} />
                          <stop offset="100%" stopColor="#2df598" stopOpacity={0.02} />
                        </linearGradient>
                        <linearGradient id="gLikes" x1="0" y1="0" x2="0" y2="1">
                          <stop offset="0%" stopColor="#5cb8ff" stopOpacity={0.3} />
                          <stop offset="100%" stopColor="#5cb8ff" stopOpacity={0.02} />
                        </linearGradient>
                      </defs>
                      <CartesianGrid stroke="#13211d" vertical={false} />
                      <XAxis dataKey="date" tick={{ fill: '#88a39b', fontSize: 10.5 }} tickFormatter={(d: string) => d.slice(5).split('-').reverse().join('/')} axisLine={{ stroke: '#1a2d28' }} tickLine={false} minTickGap={24} />
                      <YAxis tick={{ fill: '#88a39b', fontSize: 10.5 }} tickFormatter={(v: number) => fmtCompact(v)} axisLine={false} tickLine={false} width={54} />
                      <Tooltip contentStyle={CHART_TOOLTIP} labelFormatter={(d) => `Dia ${String(d).split('-').reverse().join('/')}`} formatter={(value: any, name: any) => [fmtNumber(Number(value)), name === 'views' ? 'Visualizações' : name === 'likes' ? 'Curtidas' : name === 'comments' ? 'Comentários' : name === 'shares' ? 'Compartilhamentos' : 'Publicações']} />
                      <Area type="monotone" dataKey="views" stroke="#2df598" strokeWidth={2} fill="url(#gViews)" name="views" />
                      <Area type="monotone" dataKey="likes" stroke="#5cb8ff" strokeWidth={1.6} fill="url(#gLikes)" name="likes" />
                      <Area type="monotone" dataKey="comments" stroke="#b393ff" strokeWidth={1.4} fill="transparent" name="comments" />
                    </AreaChart>
                  </ResponsiveContainer>
                </div>
              )}
            </SectionCard>

            <SectionCard title={<><Sparkles size={15} className="text-green" /> Desempenho por plataforma</>} subtitle="Publicações reais com métricas">
              {o.byPlatform.length === 0 ? (
                <EmptyState icon={<BarChart3 size={28} />} title="Sem dados por plataforma" />
              ) : (
                <>
                  <div style={{ width: '100%', height: 150 }}>
                    <ResponsiveContainer>
                      <BarChart data={o.byPlatform} margin={{ top: 6, right: 6, left: -16, bottom: 0 }}>
                        <CartesianGrid stroke="#13211d" vertical={false} />
                        <XAxis dataKey="platformLabel" tick={{ fill: '#88a39b', fontSize: 10.5 }} axisLine={{ stroke: '#1a2d28' }} tickLine={false} />
                        <YAxis tick={{ fill: '#88a39b', fontSize: 10.5 }} tickFormatter={(v: number) => fmtCompact(v)} axisLine={false} tickLine={false} width={48} />
                        <Tooltip contentStyle={CHART_TOOLTIP} cursor={{ fill: 'rgba(45,245,152,0.05)' }} formatter={(value: any) => [fmtNumber(Number(value)), 'Visualizações']} />
                        <Bar dataKey="views" radius={[6, 6, 0, 0]} maxBarSize={46}>
                          {o.byPlatform.map((p) => <Cell key={p.platform} fill={platformColor[p.platform] ?? '#2df598'} />)}
                        </Bar>
                      </BarChart>
                    </ResponsiveContainer>
                  </div>
                  <div className="table-wrap mt-8">
                    <table className="tbl">
                      <thead><tr><th>Plataforma</th><th className="right">Pub.</th><th className="right">Views</th><th className="right">Engaj.</th></tr></thead>
                      <tbody>
                        {o.byPlatform.map((p) => (
                          <tr key={p.platform}>
                            <td><span className="flex items-center gap-6"><span className="dot" style={{ background: platformColor[p.platform] ?? '#2df598' }} /> {p.platformLabel || platformLabel(p.platform)}</span></td>
                            <td className="right mono">{p.publications}</td>
                            <td className="right mono">{fmtCompact(p.views)}</td>
                            <td className="right mono">{fmtPercent(p.engagementRate)}</td>
                          </tr>
                        ))}
                      </tbody>
                    </table>
                  </div>
                </>
              )}
            </SectionCard>
          </div>

          <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 1fr) minmax(0, 1.6fr)', gap: 16 }}>
            <SectionCard title={<><BarChart3 size={15} className="text-green" /> Por categoria editorial</>} subtitle="Views e engajamento agregados">
              {o.byCategory.length === 0 ? <EmptyState icon={<BarChart3 size={28} />} title="Sem dados por categoria" /> : (
                <div className="flex flex-col gap-8">
                  {o.byCategory.map((c, i) => {
                    const max = Math.max(...o.byCategory.map((x) => x.views), 1);
                    return (
                      <div key={c.category}>
                        <div className="flex items-center justify-between" style={{ fontSize: 12.5, marginBottom: 4 }}>
                          <span style={{ fontWeight: 600 }}>{c.categoryLabel || categoryLabel(c.category)} <span className="dim">· {c.publications} pub.</span></span>
                          <span className="mono">{fmtCompact(c.views)} views · {fmtPercent(c.engagementRate)}</span>
                        </div>
                        <div style={{ height: 8, borderRadius: 6, background: 'var(--panel-3)', overflow: 'hidden' }}>
                          <div style={{ height: '100%', width: `${Math.max(2, (c.views / max) * 100)}%`, background: PLATFORM_COLORS[i % PLATFORM_COLORS.length], borderRadius: 6 }} />
                        </div>
                      </div>
                    );
                  })}
                </div>
              )}
            </SectionCard>

            <SectionCard title={<><Eye size={15} className="text-green" /> Top vídeos por visualizações</>} subtitle="Última medição real por publicação" pad={false}>
              {o.topVideos.length === 0 ? <div className="card-body"><EmptyState icon={<Eye size={28} />} title="Nenhuma métrica real ainda">Quando houver publicações reais com métricas coletadas, os melhores vídeos aparecerão aqui.</EmptyState></div> : (
                <div className="table-wrap">
                  <table className="tbl">
                    <thead><tr><th>Vídeo</th><th>Plataforma</th><th className="right">Views</th><th className="right">Curt.</th><th className="right">Coment.</th><th className="right">Engaj.</th><th className="right">Medido</th></tr></thead>
                    <tbody>
                      {o.topVideos.map((v) => (
                        <tr key={`${v.videoId}-${v.platform}`}>
                          <td style={{ maxWidth: 280 }}>
                            <div className="cell-main truncate" title={v.title}>{v.title}</div>
                            <div className="cell-sub">{v.videoCode} · {v.channelName} · {v.categoryLabel || '—'}</div>
                          </td>
                          <td><Badge tone="gray">{v.platformLabel || platformLabel(v.platform)}</Badge>{v.externalUrl && <a href={v.externalUrl} target="_blank" rel="noreferrer" className="btn btn-sm btn-ghost btn-icon" title="Abrir publicação"><ExternalLink size={12} /></a>}</td>
                          <td className="right mono" style={{ fontWeight: 700 }}>{fmtNumber(v.views)}</td>
                          <td className="right mono">{fmtNumber(v.likes)}</td>
                          <td className="right mono">{fmtNumber(v.comments)}</td>
                          <td className="right mono">{fmtPercent(v.engagementRate)}</td>
                          <td className="right nowrap muted" style={{ fontSize: 12 }}>{fmtDateTime(v.capturedAt)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </SectionCard>
          </div>

          <SectionCard
            title={<><Lightbulb size={15} className="text-green" /> Recomendações ({o.recommendationsActive} ativa(s))</>}
            subtitle={recs.data?.note ?? 'Recomendações são geradas apenas a partir de métricas reais.'}
            actions={
              <>
                <button className="btn btn-sm" onClick={() => generate(true)} disabled={busy !== null} title="Usa o Analyst Agent (LLM) se houver provedor real configurado; caso contrário, usa heurística sobre métricas reais.">
                  {busy === 'generate' ? <span className="spinner" /> : <Sparkles size={13} />} Gerar com Analyst Agent
                </button>
                <button className="btn btn-sm btn-ghost" onClick={() => recs.refetch()} disabled={recs.isFetching}><RefreshCw size={13} className={recs.isFetching ? 'spin' : ''} /></button>
              </>
            }
          >
            <div className="flex items-center gap-8 mb-12">
              <label className="flex items-center gap-6 muted" style={{ fontSize: 12.5, cursor: 'pointer' }}>
                <input type="checkbox" checked={showDismissed} onChange={(e) => setShowDismissed(e.target.checked)} style={{ accentColor: 'var(--green)' }} /> Mostrar recomendações dispensadas
              </label>
            </div>
            {recs.isLoading ? <LoadingBlock label="Carregando recomendações…" /> : recs.isError ? <ErrorAlert error={recs.error} onRetry={() => recs.refetch()} /> : (recs.data?.items ?? []).length === 0 ? (
              <EmptyState icon={<Lightbulb size={28} />} title="Nenhuma recomendação">
                Recomendações são criadas pelo Analytics Worker ou por “Gerar recomendações”, sempre com base em métricas reais coletadas. Sem métricas reais, nada é inventado.
              </EmptyState>
            ) : (
              <div className="grid grid-2" style={{ gap: 12 }}>
                {recs.data!.items.map((r) => (
                  <article key={r.id} className={`reco ${r.isDismissed ? 'dismissed' : ''}`}>
                    <div className="flex items-start gap-8">
                      <div className="grow">
                        <div style={{ fontWeight: 700, fontSize: 13.5 }}>{r.title}</div>
                        <div className="cell-sub">{r.createdAt ? fmtDateTime(r.createdAt) : ''} · {r.sourceLabel}</div>
                      </div>
                      {!r.isDismissed && (
                        <button className="btn btn-sm btn-ghost btn-icon" title="Dispensar recomendação" disabled={busy !== null} onClick={() => dismiss(r.id)}><X size={13} /></button>
                      )}
                      {r.isDismissed && <Badge tone="gray">dispensada</Badge>}
                    </div>
                    <div style={{ fontSize: 12.5, lineHeight: 1.55, color: 'var(--text-2)', whiteSpace: 'pre-wrap' }}>{r.body}</div>
                    {r.basis && <div className="code-line" style={{ fontSize: 11 }}>base: {r.basis}</div>}
                  </article>
                ))}
              </div>
            )}
          </SectionCard>
        </>
      )}
    </>
  );
}
