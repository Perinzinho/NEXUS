import { useMemo, useState } from 'react';
import { Link } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, Ban, CheckCircle2, Clock, Hourglass, ListVideo, PauseCircle, Play, RefreshCw, RotateCcw, Send, XCircle,
} from 'lucide-react';
import { api, errorMessage, type Paged } from '../lib/api';
import { fmtDateTime, fmtRelative, fmtUsd, shortRef } from '../lib/format';
import {
  Badge, DemoBadge, EmptyState, ErrorAlert, LoadingBlock, PageHead, ProgressBar, SectionCard, StatCard, StatusBadge, Tabs, useToast,
} from '../components/ui';
import type { DashboardSummary } from '../components/Layout';

type Item = {
  id: string; referenceCode: string; channelName: string; topicTitle?: string | null; topicHint?: string | null;
  status: string; statusLabel: string; progress: number; retryCount: number; maxRetries: number; remediationCount: number;
  isDemo: boolean; errorMessage?: string | null; failedStep?: string | null; scheduledAt?: string | null; startedAt?: string | null;
  completedAt?: string | null; createdAt: string; updatedAt?: string | null; cancelRequested: boolean;
  video?: { id: string; code: string; qualityStatus: string; durationSeconds: number } | null;
  publicationsTotal: number; publicationsPublished: number; costUsd: number;
};

const IN_PROGRESS = ['Researching', 'ScriptGeneration', 'Storyboarding', 'AudioGeneration', 'VisualGeneration', 'Rendering', 'QualityCheck'];
const ACTIVE = ['Pending', ...IN_PROGRESS, 'ReadyToPublish', 'Publishing'];

const STEP_LABEL: Record<string, string> = {
  Pending: 'Aguardando worker', Researching: 'Pesquisando fontes', ScriptGeneration: 'Gerando roteiro', Storyboarding: 'Criando storyboard',
  AudioGeneration: 'Gerando narração', VisualGeneration: 'Gerando imagens', Rendering: 'Renderizando vídeo', QualityCheck: 'Controle de qualidade',
  ReadyToPublish: 'Aguardando publicação', Publishing: 'Publicando nas plataformas', Published: 'Publicado', Failed: 'Falhou', Cancelled: 'Cancelado',
};

export default function Fila() {
  const qc = useQueryClient();
  const toast = useToast();
  const [tab, setTab] = useState('active');
  const [busy, setBusy] = useState<string | null>(null);

  const q = useQuery({
    queryKey: ['fila'],
    queryFn: () => api<Paged<Item>>('/productions?pageSize=200'),
    refetchInterval: 4000,
  });
  const summary = useQuery({ queryKey: ['dashboard-summary'], queryFn: () => api<DashboardSummary>('/dashboard/summary'), refetchInterval: 15000 });

  const invalidate = () => {
    qc.invalidateQueries({ queryKey: ['fila'] });
    qc.invalidateQueries({ queryKey: ['productions'] });
    qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
    qc.invalidateQueries({ queryKey: ['production'] });
  };

  const act = async (key: string, fn: () => Promise<any>) => {
    setBusy(key);
    try {
      const res = await fn();
      toast.push('success', res?.message || 'Operação concluída.');
      invalidate();
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setBusy(null);
    }
  };

  const all = q.data?.items ?? [];
  const buckets = useMemo(() => {
    const pending = all.filter((i) => i.status === 'Pending' || (i.status === 'Pending' && i.scheduledAt));
    const inProgress = all.filter((i) => IN_PROGRESS.includes(i.status));
    const ready = all.filter((i) => i.status === 'ReadyToPublish');
    const publishing = all.filter((i) => i.status === 'Publishing');
    const active = all.filter((i) => ACTIVE.includes(i.status)).sort((a, b) => {
      const rank = (s: string) => (s === 'Pending' ? 0 : IN_PROGRESS.includes(s) ? 1 : s === 'ReadyToPublish' ? 2 : 3);
      const diff = rank(a.status) - rank(b.status);
      if (diff !== 0) return diff;
      return new Date(a.createdAt).getTime() - new Date(b.createdAt).getTime();
    });
    const failed = all.filter((i) => i.status === 'Failed').sort((a, b) => new Date(b.completedAt ?? b.updatedAt ?? b.createdAt).getTime() - new Date(a.completedAt ?? a.updatedAt ?? a.createdAt).getTime());
    const cancelled = all.filter((i) => i.status === 'Cancelled');
    const published = all.filter((i) => i.status === 'Published').sort((a, b) => new Date(b.completedAt ?? b.updatedAt ?? b.createdAt).getTime() - new Date(a.completedAt ?? a.updatedAt ?? a.createdAt).getTime());
    const scheduled = all.filter((i) => (i.status === 'Pending' || i.status === 'ReadyToPublish') && i.scheduledAt && new Date(i.scheduledAt).getTime() > Date.now());
    return { pending, inProgress, ready, publishing, active, failed, cancelled, published, scheduled };
  }, [all]);

  const sys = summary.data?.system;
  const fin = summary.data?.finance;

  const renderRows = (items: Item[], mode: 'active' | 'failed' | 'published') => (
    <div className="table-wrap">
      <table className="tbl">
        <thead>
          <tr>
            {mode === 'active' && <th style={{ width: 44 }}>#</th>}
            <th>Produção</th><th>Etapa atual</th><th>Status</th>
            {mode !== 'published' && <th style={{ width: 170 }}>Progresso</th>}
            {mode === 'published' && <th>Vídeo</th>}
            <th>Publicações</th>
            <th className="right">Custo</th>
            <th className="right">{mode === 'active' ? 'Na fila / início' : mode === 'failed' ? 'Falhou em' : 'Concluída em'}</th>
            <th className="right">Ações</th>
          </tr>
        </thead>
        <tbody>
          {items.map((p, idx) => (
            <tr key={p.id}>
              {mode === 'active' && <td className="mono dim">{String(idx + 1).padStart(2, '0')}</td>}
              <td>
                <Link to={`/producao/${p.id}`} className="cell-main" style={{ color: 'var(--text)' }}>{p.referenceCode}</Link> {p.isDemo && <DemoBadge small />}
                <div className="cell-sub truncate" style={{ maxWidth: 300 }}>{p.topicTitle || p.topicHint || 'Pauta a definir pela pesquisa'} · {p.channelName}</div>
              </td>
              <td>
                <div style={{ fontSize: 12.5, fontWeight: 600 }}>{STEP_LABEL[p.status] ?? p.status}</div>
                {mode === 'active' && p.status === 'Pending' && (
                  <div className="cell-sub">{p.scheduledAt && new Date(p.scheduledAt).getTime() > Date.now() ? `Agendada para ${fmtDateTime(p.scheduledAt)}` : 'Aguardando um worker livre'}</div>
                )}
                {mode === 'active' && p.retryCount > 0 && <div className="cell-sub">tentativa {p.retryCount + 1} de {p.maxRetries + 1}{p.remediationCount > 0 ? ` · ${p.remediationCount} correção(ões) de QC` : ''}</div>}
                {mode === 'failed' && <div className="cell-sub" style={{ color: 'var(--red)', maxWidth: 320, whiteSpace: 'normal' }}><strong>{p.failedStep}:</strong> {p.errorMessage || 'erro não informado'}</div>}
              </td>
              <td>
                <StatusBadge status={p.status} label={p.statusLabel} />
                {p.cancelRequested && p.status !== 'Cancelled' && <div className="cell-sub text-amber">cancelamento solicitado</div>}
              </td>
              {mode !== 'published' && (
                <td>
                  <ProgressBar value={p.progress} striped={ACTIVE.includes(p.status)} tone={p.status === 'Failed' ? 'red' : undefined} />
                  <div className="cell-sub mono">{Math.round(p.progress)}% · {p.retryCount}/{p.maxRetries} tentativas</div>
                </td>
              )}
              {mode === 'published' && <td className="mono" style={{ fontSize: 11.5 }}>{p.video ? <>{p.video.code}<div className="cell-sub">{p.video.qualityStatus === 'Passed' ? 'QC aprovado' : p.video.qualityStatus}</div></> : <span className="dim">—</span>}</td>}
              <td>{p.publicationsTotal > 0 ? <Badge tone={p.publicationsPublished === p.publicationsTotal ? 'green' : 'amber'}>{p.publicationsPublished}/{p.publicationsTotal} publicadas</Badge> : <span className="dim">—</span>}</td>
              <td className="right mono" style={{ fontSize: 12 }}>{fmtUsd(p.costUsd)}</td>
              <td className="right nowrap muted" style={{ fontSize: 12 }}>
                {mode === 'active' ? <>{p.startedAt ? `início ${fmtRelative(p.startedAt)}` : fmtRelative(p.createdAt)}<div className="cell-sub">{fmtDateTime(p.startedAt ?? p.createdAt)}</div></> :
                  mode === 'failed' ? <>{fmtRelative(p.completedAt)}<div className="cell-sub">{fmtDateTime(p.completedAt)}</div></> :
                    <>{fmtRelative(p.completedAt)}<div className="cell-sub">{fmtDateTime(p.completedAt)}</div></>}
              </td>
              <td className="right nowrap">
                {mode === 'active' && p.status !== 'Publishing' && !p.cancelRequested && (
                  <button className="btn btn-sm btn-danger" disabled={busy === `c-${p.id}`} onClick={() => {
                    if (!window.confirm(`Cancelar a produção ${p.referenceCode}?`)) return;
                    act(`c-${p.id}`, () => api(`/productions/${p.id}/cancel`, { method: 'POST' }));
                  }}><Ban size={12} /> Cancelar</button>
                )}
                {mode === 'failed' && (
                  <button className="btn btn-sm btn-primary" disabled={busy === `r-${p.id}`} onClick={() => act(`r-${p.id}`, () => api(`/productions/${p.id}/retry`, { method: 'POST' }))}>
                    <RotateCcw size={12} /> Reenfileirar
                  </button>
                )}
                {mode === 'published' && <Link to={`/producao/${p.id}`} className="btn btn-sm btn-ghost">Detalhes</Link>}
              </td>
            </tr>
          ))}
        </tbody>
      </table>
    </div>
  );

  return (
    <>
      <PageHead
        title="Fila de vídeos"
        desc="Acompanhe em tempo real o que está na fila, em processamento, aguardando publicação ou falhou. Atualização automática a cada 4 segundos."
        actions={
          <>
            <button className="btn" onClick={() => q.refetch()} disabled={q.isFetching}><RefreshCw size={14} /> Atualizar</button>
            <Link to="/producao" className="btn btn-primary"><Play size={14} /> Nova produção</Link>
          </>
        }
      />

      {(sys?.paused || sys?.workersEnabled === false) && (
        <div className="alert alert-warn mb-16">
          {sys.paused ? <PauseCircle size={17} /> : <AlertTriangle size={17} />}
          <div className="grow">
            <strong>{sys.paused ? 'Automação pausada.' : 'Workers desligados.'}</strong>{' '}
            {sys.paused ? (sys.pauseReason || '') : 'Nenhuma produção sai de “Na fila” enquanto WORKERS_ENABLED=false.'}{' '}
            {sys.paused && sys.blockReason && sys.blockReason !== sys.pauseReason ? sys.blockReason : ''}
          </div>
          <Link to="/configuracoes" className="btn btn-sm">Configurações</Link>
        </div>
      )}

      <div className="grid grid-5 mb-16">
        <StatCard label="Na fila" value={buckets.pending.length} icon={<Hourglass size={15} />} tone="blue" hint={buckets.scheduled.length > 0 ? `${buckets.scheduled.length} agendada(s) para depois` : 'aguardando worker livre'} />
        <StatCard label="Em processamento" value={buckets.inProgress.length} icon={<Clock size={15} />} tone="amber" hint={buckets.inProgress.length > 0 ? 'pipeline em execução' : 'nenhuma etapa rodando'} />
        <StatCard label="Prontas para publicar" value={buckets.ready.length} icon={<CheckCircle2 size={15} />} hint="QC aprovado, aguardando publicação" />
        <StatCard label="Publicando" value={buckets.publishing.length} icon={<Send size={15} />} tone="violet" hint="envio às plataformas em andamento" />
        <StatCard label="Falhas" value={buckets.failed.length} icon={<XCircle size={15} />} tone="red" hint={buckets.failed.length > 0 ? 'podem ser reenfileiradas' : 'nenhuma falha registrada'} />
      </div>

      {fin && (
        <div className="card card-pad mb-16 flex items-center gap-16 wrap" style={{ padding: '11px 18px' }}>
          <div className="flex items-center gap-8" style={{ fontSize: 12.5 }}><ListVideo size={15} className="text-green" /> <span className="muted">Fila total:</span> <strong>{buckets.active.length} ativa(s)</strong> de {q.data?.total ?? 0} produção(ões)</div>
          <div className="flex items-center gap-8" style={{ fontSize: 12.5 }}><span className="muted">Produções reais hoje:</span> <strong>{fin.productionsToday}{fin.dailyProductionLimit > 0 ? ` / ${fin.dailyProductionLimit}` : ''}</strong></div>
          <div className="flex items-center gap-8" style={{ fontSize: 12.5 }}><span className="muted">Custo real hoje:</span> <strong>{fmtUsd(fin.costTodayRealUsd)}</strong>{fin.dailyLimitUsd > 0 && <span className="muted">de {fmtUsd(fin.dailyLimitUsd)}</span>}</div>
          <div className="grow" />
          <div className="muted" style={{ fontSize: 12 }}>{summary.data ? `Orçamento: ${fin.budgetExceeded ? 'excedido' : 'ok'} · automação ${sys?.paused ? 'pausada' : 'ativa'}` : ''}</div>
        </div>
      )}

      <div className="card">
        <div style={{ padding: '8px 16px 0' }}>
          <Tabs
            active={tab}
            onChange={setTab}
            tabs={[
              { id: 'active', label: 'Fila ativa', count: buckets.active.length },
              { id: 'failed', label: 'Falhas', count: buckets.failed.length },
              { id: 'published', label: 'Publicadas recentemente', count: buckets.published.length },
              { id: 'cancelled', label: 'Canceladas', count: buckets.cancelled.length },
            ]}
          />
        </div>
        {q.isLoading ? <LoadingBlock /> : q.isError ? <div className="card-body"><ErrorAlert error={q.error} onRetry={() => q.refetch()} /></div> : (
          <div className="card-body" style={{ paddingTop: 4 }}>
            {tab === 'active' && (buckets.active.length === 0 ? (
              <EmptyState icon={<CheckCircle2 size={30} />} title="Fila vazia — nenhuma produção ativa">
                Tudo em dia! Inicie uma nova produção em <Link to="/producao">Produção</Link>.
              </EmptyState>
            ) : renderRows(buckets.active, 'active'))}
            {tab === 'failed' && (buckets.failed.length === 0 ? <EmptyState icon={<CheckCircle2 size={30} />} title="Nenhuma falha registrada" /> : renderRows(buckets.failed, 'failed'))}
            {tab === 'published' && (buckets.published.length === 0 ? <EmptyState icon={<ListVideo size={30} />} title="Nenhuma produção publicada ainda" /> : renderRows(buckets.published.slice(0, 30), 'published'))}
            {tab === 'cancelled' && (buckets.cancelled.length === 0 ? <EmptyState icon={<Ban size={30} />} title="Nenhuma produção cancelada" /> : (
              <div className="table-wrap">
                <table className="tbl">
                  <thead><tr><th>Produção</th><th>Canal</th><th className="right">Cancelada em</th></tr></thead>
                  <tbody>
                    {buckets.cancelled.map((p) => (
                      <tr key={p.id}>
                        <td><Link to={`/producao/${p.id}`} className="cell-main" style={{ color: 'var(--text)' }}>{p.referenceCode}</Link> {p.isDemo && <DemoBadge small />}<div className="cell-sub">{p.topicTitle || p.topicHint || '—'}</div></td>
                        <td>{p.channelName}</td>
                        <td className="right nowrap muted">{fmtDateTime(p.completedAt)}</td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            ))}
          </div>
        )}
      </div>
    </>
  );
}
