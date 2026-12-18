import { useEffect, useState } from 'react';
import { Link } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  CheckCircle2, Download, ExternalLink, Eye, Film, Heart, MessageCircle, Play, RefreshCw, Search, Share2, ShieldCheck, XCircle,
} from 'lucide-react';
import { api, apiUrl, type Paged } from '../lib/api';
import { fmtBytes, fmtCompact, fmtDateTime, fmtDuration, fmtPercent, fmtRelative, fmtSeconds } from '../lib/format';
import {
  Badge, CATEGORY_OPTIONS, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, Modal, PageHead, Pagination, SectionCard, StatusBadge, categoryLabel, platformLabel,
} from '../components/ui';

type VideoItem = {
  id: string; code: string; productionId: string; productionRef: string; productionStatus: string; channelId: string; channelName: string;
  topicId?: string | null; topicTitle?: string | null; category: string; categoryLabel: string; title: string; description: string;
  fileName: string; fileSizeBytes: number; durationSeconds: number; width: number; height: number; fps: number;
  qualityStatus: string; qualityLabel: string; qualityScore: number; isDemo: boolean; version: number; createdAt: string;
  publicationsTotal: number; publicationsPublished: number;
  metrics: { available: boolean; views: number; likes: number; comments: number; shares: number; engagementRate: number };
  streamUrl: string;
};

export default function Videos() {
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [channelId, setChannelId] = useState('');
  const [category, setCategory] = useState('');
  const [qualityStatus, setQualityStatus] = useState('');
  const [isDemo, setIsDemo] = useState('');
  const [page, setPage] = useState(1);
  const [selected, setSelected] = useState<string | null>(null);

  useEffect(() => { const t = window.setTimeout(() => { setQDebounced(q); setPage(1); }, 350); return () => window.clearTimeout(t); }, [q]);
  useEffect(() => { setPage(1); }, [channelId, category, qualityStatus, isDemo]);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: { id: string; name: string }[] }>('/channels') });
  const list = useQuery({
    queryKey: ['videos', { q: qDebounced, channelId, category, qualityStatus, isDemo, page }],
    queryFn: () => {
      const sp = new URLSearchParams();
      if (qDebounced) sp.set('q', qDebounced);
      if (channelId) sp.set('channelId', channelId);
      if (category) sp.set('category', category);
      if (qualityStatus) sp.set('qualityStatus', qualityStatus);
      if (isDemo) sp.set('isDemo', isDemo);
      sp.set('page', String(page)); sp.set('pageSize', '12');
      return api<Paged<VideoItem>>(`/videos?${sp.toString()}`);
    },
  });

  const hasFilters = !!(q || channelId || category || qualityStatus || isDemo);

  return (
    <>
      <PageHead
        title="Biblioteca de vídeos"
        desc="Todos os vídeos renderizados pelo pipeline, com player, controle de qualidade, publicações e métricas reais quando existirem."
        actions={<button className="btn" onClick={() => list.refetch()} disabled={list.isFetching}><RefreshCw size={14} /> Atualizar</button>}
      />

      <SectionCard className="mb-16">
        <div className="filters">
          <Field label="Buscar" className="grow" >
            <div style={{ position: 'relative', minWidth: 220 }}>
              <Search size={14} style={{ position: 'absolute', left: 10, top: 10, color: 'var(--dim)' }} />
              <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Título, código ou descrição…" value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
          </Field>
          <Field label="Canal">
            <select className="select select-sm" value={channelId} onChange={(e) => setChannelId(e.target.value)}>
              <option value="">Todos</option>
              {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select>
          </Field>
          <Field label="Categoria">
            <select className="select select-sm" value={category} onChange={(e) => setCategory(e.target.value)}>
              <option value="">Todas</option>
              {CATEGORY_OPTIONS.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
          </Field>
          <Field label="Qualidade">
            <select className="select select-sm" value={qualityStatus} onChange={(e) => setQualityStatus(e.target.value)}>
              <option value="">Todas</option>
              <option value="Passed">Aprovado</option>
              <option value="Failed">Reprovado</option>
              <option value="Pending">Pendente</option>
            </select>
          </Field>
          <Field label="Origem">
            <select className="select select-sm" value={isDemo} onChange={(e) => setIsDemo(e.target.value)}>
              <option value="">Reais e demo</option>
              <option value="false">Somente reais</option>
              <option value="true">Somente demo</option>
            </select>
          </Field>
          {hasFilters && <button className="btn btn-sm btn-ghost" onClick={() => { setQ(''); setChannelId(''); setCategory(''); setQualityStatus(''); setIsDemo(''); }}>Limpar filtros</button>}
        </div>
      </SectionCard>

      {list.isLoading ? <LoadingBlock label="Carregando biblioteca…" /> : list.isError ? <ErrorAlert error={list.error} onRetry={() => list.refetch()} /> : !list.data || list.data.items.length === 0 ? (
        <div className="card"><EmptyState icon={<Film size={32} />} title={hasFilters ? 'Nenhum vídeo encontrado com esses filtros' : 'Nenhum vídeo na biblioteca ainda'}>
          {hasFilters ? 'Tente limpar os filtros.' : <>Os vídeos aparecem aqui quando uma produção é renderizada e aprovada no QC. <Link to="/producao">Iniciar uma produção</Link>.</>}
        </EmptyState></div>
      ) : (
        <>
          <div className="grid grid-4" style={{ gap: 16 }}>
            {list.data.items.map((v) => (
              <article key={v.id} className="card video-card">
                <div className="video-thumb" onClick={() => setSelected(v.id)} role="button" aria-label={`Assistir ${v.title}`}>
                  <video src={`${apiUrl(v.streamUrl)}#t=0.8`} muted playsInline preload="metadata" style={{ width: '100%', height: '100%', objectFit: 'cover', display: 'block' }} />
                  <div className="overlay">
                    <div className="flex items-center gap-6 wrap">
                      {v.isDemo && <DemoBadge small />}
                      <Badge tone={v.qualityStatus === 'Passed' ? 'green' : v.qualityStatus === 'Failed' ? 'red' : 'gray'}>{v.qualityLabel}</Badge>
                      {v.version > 1 && <Badge tone="violet">v{v.version}</Badge>}
                    </div>
                    <div className="play-orb"><Play size={20} /></div>
                    <div className="flex items-center justify-between gap-8" style={{ color: '#fff' }}>
                      <span className="mono" style={{ fontSize: 11 }}>{fmtDuration(v.durationSeconds)} · {v.width}×{v.height}</span>
                      <span className="mono" style={{ fontSize: 10.5, opacity: 0.8 }}>{v.code}</span>
                    </div>
                  </div>
                </div>
                <div className="video-meta">
                  <div className="video-title" title={v.title}>{v.title}</div>
                  <div className="cell-sub">{v.channelName} · {v.categoryLabel || categoryLabel(v.category)}</div>
                  <div className="flex items-center gap-8 wrap" style={{ fontSize: 11.5 }}>
                    <span className="chip">{fmtRelative(v.createdAt)}</span>
                    <span className="chip"><Share2 size={11} /> {v.publicationsPublished}/{v.publicationsTotal}</span>
                    {v.metrics.available ? <span className="chip text-green"><Eye size={11} /> {fmtCompact(v.metrics.views)}</span> : <span className="chip dim" title="Sem métricas reais coletadas para este vídeo">sem métricas reais</span>}
                  </div>
                  <div className="flex items-center gap-6 mt-4">
                    <button className="btn btn-sm btn-primary grow" onClick={() => setSelected(v.id)}><Play size={12} /> Assistir</button>
                    <Link className="btn btn-sm" to={`/producao/${v.productionId}`} title="Abrir produção">Produção</Link>
                  </div>
                </div>
              </article>
            ))}
          </div>
          <div className="card mt-16">
            <Pagination page={list.data.page} totalPages={list.data.totalPages} total={list.data.total} pageSize={list.data.pageSize} onPage={(p) => { setPage(p); window.scrollTo({ top: 0, behavior: 'smooth' }); }} />
          </div>
        </>
      )}

      <VideoModal id={selected} onClose={() => setSelected(null)} />
    </>
  );
}

function VideoModal({ id, onClose }: { id: string | null; onClose: () => void }) {
  const detail = useQuery({
    queryKey: ['video', id],
    queryFn: () => api<any>(`/videos/${id}`),
    enabled: !!id,
  });
  if (!id) return null;
  const d = detail.data;
  const v = d?.video;
  return (
    <Modal open={!!id} onClose={onClose} size="xwide" title={v ? <span className="flex items-center gap-8 wrap">{v.code} {v.isDemo && <DemoBadge />} <span className="muted" style={{ fontWeight: 500, fontSize: 13 }}>{v.durationSeconds ? fmtDuration(v.durationSeconds) : ''}</span></span> : 'Vídeo'}>
      {detail.isLoading ? <LoadingBlock /> : detail.isError ? <ErrorAlert error={detail.error} onRetry={() => detail.refetch()} /> : !v ? null : (
        <div className="grid" style={{ gridTemplateColumns: 'minmax(0, 300px) minmax(0, 1fr)', gap: 20 }}>
          <div>
            <video className="video-frame" style={{ aspectRatio: '9 / 16', width: '100%', maxHeight: 560, objectFit: 'contain' }} controls autoPlay src={apiUrl(v.streamUrl)} />
            <div className="flex gap-8 mt-12">
              <a className="btn btn-sm btn-primary grow" href={apiUrl(v.downloadUrl)} download><Download size={13} /> Baixar MP4</a>
              <Link className="btn btn-sm" to={`/producao/${v.productionId}`} onClick={onClose}>Produção</Link>
            </div>
          </div>
          <div className="flex flex-col gap-12" style={{ minWidth: 0 }}>
            <div>
              <div style={{ fontWeight: 800, fontSize: 18, lineHeight: 1.25 }}>{v.title}</div>
              <div className="muted mt-4" style={{ fontSize: 12.5 }}>{v.channelName} · {v.categoryLabel} · {v.productionRef} · {fmtDateTime(v.createdAt)}</div>
            </div>
            <div className="flex gap-6 wrap">
              <StatusBadge status={v.qualityStatus} label={`QC: ${v.qualityLabel} (${v.qualityScore}/100)`} />
              <Badge tone="gray">{v.width}×{v.height} · {v.fps} fps</Badge>
              <Badge tone="gray">{fmtBytes(v.fileSizeBytes)}</Badge>
              <Badge tone="gray">{fmtSeconds(v.durationSeconds)}</Badge>
              {v.version > 1 && <Badge tone="violet">versão {v.version}</Badge>}
            </div>
            <div>
              <div className="field-label">Descrição</div>
              <p style={{ fontSize: 13, whiteSpace: 'pre-wrap' }} className="muted">{v.description || '—'}</p>
            </div>

            {v.qualityReport && (
              <div>
                <div className="field-label flex items-center gap-6"><ShieldCheck size={14} className="text-green" /> Controle de qualidade — {v.qualityReport.summary}</div>
                <div className="grid grid-2 mt-8" style={{ gap: 6 }}>
                  {(v.qualityReport.checks ?? []).map((c: any) => (
                    <div key={c.id} className="flex items-start gap-6" style={{ fontSize: 12 }}>
                      {c.passed ? <CheckCircle2 size={13} className="text-green" style={{ marginTop: 2, flex: 'none' }} /> : <XCircle size={13} className="text-red" style={{ marginTop: 2, flex: 'none' }} />}
                      <span><strong>{c.title}</strong><span className="muted"> — {c.detail}</span></span>
                    </div>
                  ))}
                </div>
              </div>
            )}

            <div>
              <div className="field-label mb-8">Publicações ({d.publications.length})</div>
              {d.publications.length === 0 ? <div className="muted" style={{ fontSize: 12.5 }}>Sem publicações registradas.</div> : (
                <div className="table-wrap" style={{ border: '1px solid var(--line)', borderRadius: 10 }}>
                  <table className="tbl">
                    <thead><tr><th>Plataforma</th><th>Status</th><th>Link</th><th className="right">Publicada em</th></tr></thead>
                    <tbody>
                      {d.publications.map((p: any) => (
                        <tr key={p.id}>
                          <td><strong>{platformLabel(p.platform)}</strong> {p.isDemo && <DemoBadge small />}<div className="cell-sub">{p.attempts}/{p.maxAttempts} tentativas{p.accountName ? ` · ${p.accountName}` : ''}</div></td>
                          <td><StatusBadge status={p.status} label={p.statusLabel} />{p.errorMessage && <div className="cell-sub" style={{ color: 'var(--red)', maxWidth: 220, whiteSpace: 'normal' }}>{p.errorMessage}</div>}</td>
                          <td>{p.externalUrl ? <a href={p.externalUrl} target="_blank" rel="noreferrer" className="mono" style={{ fontSize: 11, wordBreak: 'break-all' }}>{p.externalUrl} <ExternalLink size={10} /></a> : <span className="dim">—</span>}</td>
                          <td className="right nowrap muted" style={{ fontSize: 12 }}>{fmtDateTime(p.publishedAt)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )}
            </div>

            <div>
              <div className="field-label mb-8">Métricas reais</div>
              <div className="alert alert-info" style={{ fontSize: 12, padding: '8px 11px' }}><span>{d.metricsNote}</span></div>
              {d.metricsLatest.length > 0 && (
                <div className="grid grid-4 mt-8" style={{ gap: 8 }}>
                  {d.metricsLatest.map((m: any) => (
                    <div key={m.id} className="reco" style={{ padding: '9px 11px' }}>
                      <div className="stat-label">{m.platformLabel}</div>
                      <div style={{ fontSize: 18, fontWeight: 800 }} className="flex items-center gap-6"><Eye size={14} /> {fmtCompact(m.views)}</div>
                      <div className="cell-sub flex items-center gap-8 wrap mt-4">
                        <span className="flex items-center gap-4"><Heart size={11} /> {fmtCompact(m.likes)}</span>
                        <span className="flex items-center gap-4"><MessageCircle size={11} /> {fmtCompact(m.comments)}</span>
                        <span className="flex items-center gap-4"><Share2 size={11} /> {fmtCompact(m.shares)}</span>
                      </div>
                      <div className="cell-sub">engajamento {fmtPercent(m.engagementRate)} · {fmtDateTime(m.capturedAt)}</div>
                    </div>
                  ))}
                </div>
              )}
            </div>
            <div className="code-line">arquivo: {v.fileName}{v.sha256 ? ` · sha256 ${v.sha256.slice(0, 16)}…` : ''}</div>
          </div>
        </div>
      )}
    </Modal>
  );
}
