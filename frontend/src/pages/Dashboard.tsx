import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  Activity, AlertTriangle, ArrowRight, BarChart3, CalendarClock, CheckCircle2, CircleDollarSign, Clapperboard, Eye,
  Film, ListVideo, PauseCircle, Play, Radio, RefreshCw, Send, Share2, TrendingUp, Wallet,
} from 'lucide-react';
import { Area, AreaChart, Bar, BarChart, CartesianGrid, Legend, ResponsiveContainer, Tooltip, XAxis, YAxis } from 'recharts';
import { api } from '../lib/api';
import { fmtCompact, fmtDateTime, fmtNumber, fmtPercent, fmtRelative, fmtUsd } from '../lib/format';
import { Card, DemoBadge, EmptyState, ErrorAlert, LoadingBlock, PageHead, ProgressBar, SectionCard, StatCard, StatusBadge, platformLabel } from '../components/ui';
import type { DashboardSummary } from '../components/Layout';

const tooltipStyle = { background: '#0d1a17', border: '1px solid #24413a', borderRadius: 10, fontSize: 12, color: '#e8f4f0' };

export default function Dashboard() {
  const q = useQuery({
    queryKey: ['dashboard-summary'],
    queryFn: () => api<DashboardSummary>('/dashboard/summary'),
    refetchInterval: 8000,
  });

  if (q.isLoading) return <LoadingBlock label="Carregando visão geral…" />;
  if (q.isError) return <ErrorAlert error={q.error} onRetry={() => q.refetch()} />;
  const d = q.data!;
  const p = d.production;
  const f = d.finance;
  const a = d.analytics;
  const sys = d.system;

  return (
    <>
      <PageHead
        title="Dashboard"
        desc="Visão geral da fábrica: o que está em produção agora, publicações, custos reais, orçamento e desempenho."
        actions={
          <>
            <button className="btn" onClick={() => q.refetch()} disabled={q.isFetching}><RefreshCw size={14} className={q.isFetching ? 'spin' : ''} /> Atualizar</button>
            <Link className="btn" to="/fila"><ListVideo size={14} /> Ver fila</Link>
            <Link className="btn btn-primary" to="/producao"><Play size={14} /> Nova produção</Link>
          </>
        }
      />

      {(sys.paused || !sys.workersEnabled) && (
        <div className={`alert ${sys.paused ? 'alert-warn' : 'alert-info'} mb-16`}>
          {sys.paused ? <PauseCircle size={17} /> : <AlertTriangle size={17} />}
          <div className="grow">
            <strong>{sys.paused ? (sys.pauseIsAuto ? 'Automação pausada automaticamente.' : 'Automação pausada manualmente.') : 'Workers em segundo plano desligados (WORKERS_ENABLED=false).'}</strong>{' '}
            {sys.paused && (sys.pauseReason || 'Sem motivo informado.')}
            {sys.paused && sys.blockReason && sys.blockReason !== sys.pauseReason ? ` ${sys.blockReason}` : ''}
            {!sys.workersEnabled && ' Produções e publicações não serão processadas até religar os workers.'}
          </div>
          <Link className="btn btn-sm" to="/configuracoes">Abrir configurações</Link>
        </div>
      )}

      <div className="grid grid-6 mb-16">
        <StatCard
          label="Em produção"
          value={<>{p.active}<small>agora</small></>}
          icon={<Clapperboard size={15} />}
          hint={<><span>{p.activeReal} reais</span> · <span>{p.activeDemo} demo</span></>}
        />
        <StatCard
          label="Publicados (7 dias)"
          value={p.published7d}
          icon={<CheckCircle2 size={15} />}
          hint={<><span>{p.publishedTotal} no total</span> · <span>{p.failed7d} falhas em 7d</span></>}
        />
        <StatCard
          label="Publicações pendentes"
          value={d.publications.pending}
          icon={<Send size={15} />}
          tone="blue"
          hint={<><span>{d.publications.publishedReal} reais publicadas</span>{d.publications.publishedDemo > 0 && <> · {d.publications.publishedDemo} demo</>}</>}
        />
        <StatCard
          label="Vídeos na biblioteca"
          value={d.videos.total}
          icon={<Film size={15} />}
          tone="violet"
          hint={<>{d.videos.qualityPassed} aprovados no QC</>}
        />
        <StatCard
          label="Custo real hoje"
          value={fmtUsd(f.costTodayRealUsd)}
          icon={<CircleDollarSign size={15} />}
          tone={f.dailyLimitUsd > 0 && f.costTodayRealUsd >= f.dailyLimitUsd ? 'red' : 'green'}
          hint={<>{f.dailyLimitUsd > 0 ? <>limite diário {fmtUsd(f.dailyLimitUsd)}</> : 'sem limite diário'} · demo {fmtUsd(f.costTotalDemoUsd)}</>}
        />
        <StatCard
          label="Custo real no mês"
          value={fmtUsd(f.costMonthRealUsd)}
          icon={<Wallet size={15} />}
          tone={f.budgetExceeded ? 'red' : 'amber'}
          hint={<>{f.monthlyLimitUsd > 0 ? <>limite mensal {fmtUsd(f.monthlyLimitUsd)}</> : 'sem limite mensal'} · total {fmtUsd(f.costTotalRealUsd)}</>}
        />
      </div>

      <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 2fr) minmax(0, 1fr)' }}>
        <SectionCard
          title={<><Radio size={15} className="text-green" /> Em produção agora</>}
          subtitle="Produções ativas no pipeline (atualiza a cada 8 segundos)."
          actions={<Link to="/fila" className="btn btn-sm btn-ghost">Ver fila completa <ArrowRight size={13} /></Link>}
          pad={false}
        >
          {p.activeItems.length === 0 ? (
            <EmptyState icon={<Clapperboard size={28} />} title="Nenhuma produção em andamento">
              Inicie uma produção real (com provedores configurados) ou uma demonstração em <Link to="/producao">Produção</Link>.
            </EmptyState>
          ) : (
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr><th>Produção</th><th>Status</th><th style={{ width: 190 }}>Progresso</th><th className="right">Início</th></tr>
                </thead>
                <tbody>
                  {p.activeItems.map((item: any) => (
                    <tr key={item.id}>
                      <td>
                        <Link to={`/producao/${item.id}`} className="cell-main" style={{ color: 'var(--text)' }}>{item.referenceCode}</Link>
                        {item.isDemo && <span className="ml-6" style={{ marginLeft: 6 }}><DemoBadge small /></span>}
                        <div className="cell-sub truncate" style={{ maxWidth: 340 }}>{item.topicTitle || 'Pauta a definir pela pesquisa'} · {item.channelName}</div>
                      </td>
                      <td>
                        <StatusBadge status={item.status} label={item.statusLabel} />
                        {item.retryCount > 0 && <div className="cell-sub">tentativa {item.retryCount + 1} de {item.maxRetries + 1}</div>}
                      </td>
                      <td>
                        <ProgressBar value={item.progress} striped />
                        <div className="cell-sub mono">{Math.round(item.progress)}%</div>
                      </td>
                      <td className="right nowrap"><span className="muted">{fmtRelative(item.createdAt)}</span><div className="cell-sub">{fmtDateTime(item.createdAt)}</div></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </SectionCard>

        <SectionCard title={<><CalendarClock size={15} className="text-green" /> Próximos compromissos</>} subtitle="Agendamentos ativos e publicações programadas.">
          {d.upcoming.schedules.length === 0 && d.upcoming.publications.length === 0 ? (
            <EmptyState icon={<CalendarClock size={26} />} title="Nada agendado">
              Crie agendamentos recorrentes no <Link to="/calendario">calendário</Link>.
            </EmptyState>
          ) : (
            <div className="flex flex-col gap-8">
              {d.upcoming.schedules.map((s: any) => (
                <div key={s.id} className="flex items-center gap-10" style={{ padding: '7px 0', borderBottom: '1px solid var(--line-soft)' }}>
                  <div className="stat-icon" style={{ width: 30, height: 30 }}><CalendarClock size={14} /></div>
                  <div className="grow">
                    <div style={{ fontWeight: 600, fontSize: 13 }}>{s.name} {s.isDemo && <DemoBadge small />}</div>
                    <div className="cell-sub">{s.channelName} · {s.recurrence === 'Daily' ? 'diário' : s.recurrence === 'Weekly' ? 'semanal' : 'uma vez'}</div>
                  </div>
                  <div className="right nowrap"><div className="mono" style={{ fontSize: 11.5, color: 'var(--green)' }}>{fmtDateTime(s.nextRunAt)}</div><div className="cell-sub">{fmtRelative(s.nextRunAt)}</div></div>
                </div>
              ))}
              {d.upcoming.publications.map((pub: any) => (
                <div key={pub.id} className="flex items-center gap-10" style={{ padding: '7px 0' }}>
                  <div className="stat-icon violet" style={{ width: 30, height: 30 }}><Share2 size={14} /></div>
                  <div className="grow">
                    <div className="truncate" style={{ fontWeight: 600, fontSize: 13 }}>{pub.title || 'Publicação'} {pub.isDemo && <DemoBadge small />}</div>
                    <div className="cell-sub">{platformLabel(pub.platform)} · {pub.channelName}</div>
                  </div>
                  <div className="right nowrap"><div className="mono" style={{ fontSize: 11.5, color: 'var(--blue)' }}>{fmtDateTime(pub.scheduledAt)}</div><div className="cell-sub">{fmtRelative(pub.scheduledAt)}</div></div>
                </div>
              ))}
            </div>
          )}
        </SectionCard>
      </div>

      <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 2fr) minmax(0, 1fr)' }}>
        <SectionCard title={<><BarChart3 size={15} className="text-green" /> Fluxo de produção · últimos 14 dias</>} subtitle="Produções criadas e publicadas por dia (reais x demonstração).">
          <div style={{ height: 250 }}>
            <ResponsiveContainer width="100%" height="100%">
              <BarChart data={p.chart14d} margin={{ top: 6, right: 8, left: -18, bottom: 0 }} barGap={2}>
                <CartesianGrid vertical={false} strokeDasharray="3 3" />
                <XAxis dataKey="date" tickFormatter={(v: string) => v.slice(8, 10) + '/' + v.slice(5, 7)} />
                <YAxis allowDecimals={false} />
                <Tooltip contentStyle={tooltipStyle} labelFormatter={(v: any) => fmtDateTime(String(v) + 'T12:00:00Z').slice(0, 10)} />
                <Legend wrapperStyle={{ fontSize: 12 }} />
                <Bar dataKey="createdReal" name="Criadas (reais)" fill="#2df598" radius={[4, 4, 0, 0]} maxBarSize={18} />
                <Bar dataKey="createdDemo" name="Criadas (demo)" fill="#f7b955" fillOpacity={0.55} radius={[4, 4, 0, 0]} maxBarSize={18} />
                <Bar dataKey="publishedReal" name="Publicadas (reais)" fill="#5cb8ff" radius={[4, 4, 0, 0]} maxBarSize={18} />
                <Bar dataKey="publishedDemo" name="Publicadas (demo)" fill="#b393ff" fillOpacity={0.6} radius={[4, 4, 0, 0]} maxBarSize={18} />
              </BarChart>
            </ResponsiveContainer>
          </div>
        </SectionCard>

        <div className="flex flex-col gap-16">
          <SectionCard title={<><Eye size={15} className="text-green" /> Desempenho real</>} subtitle="Somente métricas reais coletadas das plataformas.">
            {!a.hasRealMetrics ? (
              <div className="alert alert-info" style={{ fontSize: 12.5 }}>
                <AlertTriangle size={15} />
                <div>Nenhuma métrica real coletada ainda. O NEXUS não estima nem inventa números: publique com contas conectadas e rode a coleta no <Link to="/analytics">Analytics</Link>.</div>
              </div>
            ) : (
              <>
                <div className="grid grid-2" style={{ gap: 10 }}>
                  <div><div className="stat-label">Visualizações</div><div style={{ fontSize: 21, fontWeight: 800 }}>{fmtCompact(a.views)}</div></div>
                  <div><div className="stat-label">Engajamento</div><div style={{ fontSize: 21, fontWeight: 800 }}>{fmtPercent(a.engagementRate)}</div></div>
                  <div><div className="stat-label">Curtidas</div><div style={{ fontSize: 17, fontWeight: 700 }}>{fmtNumber(a.likes)}</div></div>
                  <div><div className="stat-label">Comentários</div><div style={{ fontSize: 17, fontWeight: 700 }}>{fmtNumber(a.comments)}</div></div>
                </div>
                <div className="cell-sub mt-12">Base: {a.publicationsWithMetrics} publicação(ões) real(is) com métricas.</div>
              </>
            )}
          </SectionCard>

          <SectionCard title={<><TrendingUp size={15} className="text-green" /> Publicações reais por plataforma</>}>
            {d.publications.byPlatformReal.length === 0 ? (
              <div className="muted" style={{ fontSize: 12.5 }}>Nenhuma publicação real ainda. Conecte contas em <Link to="/canais">Canais e redes sociais</Link>.</div>
            ) : (
              <div className="flex flex-col gap-10">
                {d.publications.byPlatformReal.map((pl: any) => (
                  <div key={pl.platform} className="flex items-center justify-between">
                    <span>{pl.platformLabel}</span>
                    <span className="badge badge-green">{pl.count} publicada(s)</span>
                  </div>
                ))}
              </div>
            )}
            <div className="divider" />
            <div className="flex items-center justify-between" style={{ fontSize: 12.5 }}>
              <span className="muted">Canais ativos</span><strong>{d.channels.active} de {d.channels.total}</strong>
            </div>
            <div className="flex items-center justify-between mt-8" style={{ fontSize: 12.5 }}>
              <span className="muted">Contas conectadas</span><strong>{d.accounts.connected} de {d.accounts.total}</strong>
            </div>
            <div className="flex items-center justify-between mt-8" style={{ fontSize: 12.5 }}>
              <span className="muted">Produções hoje (reais)</span><strong>{f.productionsToday}{f.dailyProductionLimit > 0 ? ` / ${f.dailyProductionLimit}` : ''}</strong>
            </div>
            {f.revenueMonth.length > 0 && (
              <>
                <div className="divider" />
                <div className="stat-label mb-8">Receita registrada no mês</div>
                {f.revenueMonth.map((r: any) => (
                  <div key={r.currency} className="flex items-center justify-between" style={{ fontSize: 13 }}>
                    <span>{r.currency}</span><strong className="text-green">{fmtNumber(r.amount, 2)}</strong>
                  </div>
                ))}
              </>
            )}
          </SectionCard>
        </div>
      </div>

      <div className="grid" style={{ gridTemplateColumns: 'minmax(0, 1.2fr) minmax(0, 1fr)' }}>
        <SectionCard title={<><Activity size={15} className="text-green" /> Últimas produções</>} actions={<Link to="/producao" className="btn btn-sm btn-ghost">Ver todas <ArrowRight size={13} /></Link>} pad={false}>
          {p.recent.length === 0 ? (
            <EmptyState icon={<Clapperboard size={26} />} title="Nenhuma produção ainda" />
          ) : (
            <div className="table-wrap">
              <table className="tbl">
                <thead><tr><th>Referência</th><th>Status</th><th>Vídeo</th><th className="right">Criada</th></tr></thead>
                <tbody>
                  {p.recent.map((r: any) => (
                    <tr key={r.id}>
                      <td>
                        <Link to={`/producao/${r.id}`} style={{ fontWeight: 600, color: 'var(--text)' }}>{r.referenceCode}</Link> {r.isDemo && <DemoBadge small />}
                        <div className="cell-sub truncate" style={{ maxWidth: 280 }}>{r.topicTitle || 'Pauta aberta'} · {r.channelName}</div>
                      </td>
                      <td>
                        <StatusBadge status={r.status} label={r.statusLabel} />
                        {r.errorMessage && <div className="cell-sub truncate" style={{ maxWidth: 220, color: 'var(--red)' }} title={r.errorMessage}>{r.errorMessage}</div>}
                      </td>
                      <td className="mono" style={{ fontSize: 11.5 }}>{r.completedAt ? fmtRelative(r.completedAt) : r.progress + '%'}</td>
                      <td className="right nowrap muted">{fmtDateTime(r.createdAt)}</td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
          )}
        </SectionCard>

        <SectionCard title={<><Activity size={15} className="text-green" /> Logs recentes</>} actions={<Link to="/logs" className="btn btn-sm btn-ghost">Monitoramento <ArrowRight size={13} /></Link>}>
          {d.recentLogs.length === 0 ? (
            <div className="muted">Sem eventos registrados.</div>
          ) : (
            <div>
              {d.recentLogs.map((l: any) => (
                <div className="log-line" key={l.id} style={{ gridTemplateColumns: '64px 72px 1fr' }}>
                  <span className="log-time" title={fmtDateTime(l.timestamp)}>{fmtRelative(l.timestamp)}</span>
                  <span className="log-cat">{l.category}</span>
                  <span style={{ color: l.level === 'Error' || l.level === 'Critical' ? '#ff9aa3' : l.level === 'Warning' ? '#ffd48a' : 'var(--text-2)' }}>{l.message}</span>
                </div>
              ))}
            </div>
          )}
        </SectionCard>
      </div>
    </>
  );
}
