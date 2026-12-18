import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, ArrowLeft, Check, CheckCircle2, Clock, ExternalLink, FileText, History, Image as ImageIcon, PanelsTopLeft,
  RefreshCw, RotateCcw, Save, Search, Sparkles, Undo2, XCircle,
} from 'lucide-react';
import { api, apiUrl, errorMessage, type Paged } from '../lib/api';
import { fmtDateTime, fmtDuration, fmtRelative, fmtSeconds } from '../lib/format';
import {
  Badge, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, PageHead, Pagination, SectionCard, StatusBadge, Tabs,
  categoryLabel, useToast,
} from '../components/ui';

type Channel = { id: string; name: string };
type ScriptItem = {
  id: string; title: string; hook: string; description: string; hashtags: string[]; topicTitle: string; topicCategory: string;
  topicCategoryLabel: string; channelId: string; channelName: string; estimatedDurationSeconds: number; status: string;
  currentVersion: number; llmProvider: string; model: string; isDemo: boolean; createdAt: string; updatedAt: string;
  narrationChars: number; scenesCount: number;
  production: { id: string; referenceCode: string; status: string; isDemo: boolean; hasVideo: boolean } | null;
};

const SCRIPT_STATUS: Record<string, { label: string; tone: 'green' | 'red' | 'blue' | 'gray' }> = {
  Draft: { label: 'Rascunho', tone: 'blue' },
  Approved: { label: 'Aprovado', tone: 'green' },
  Rejected: { label: 'Rejeitado', tone: 'red' },
  Used: { label: 'Usado em produção', tone: 'gray' },
};

function sp(params: Record<string, unknown>) {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') q.set(k, String(v));
  const s = q.toString();
  return s ? `?${s}` : '';
}

export default function Roteiros() {
  const navigate = useNavigate();
  const [status, setStatus] = useState('');
  const [channelId, setChannelId] = useState('');
  const [isDemo, setIsDemo] = useState('');
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [page, setPage] = useState(1);
  useEffect(() => { const t = window.setTimeout(() => { setQDebounced(q); setPage(1); }, 350); return () => window.clearTimeout(t); }, [q]);
  useEffect(() => { setPage(1); }, [status, channelId, isDemo]);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels') });
  const list = useQuery({
    queryKey: ['scripts', { status, channelId, isDemo, q: qDebounced, page }],
    queryFn: () => api<Paged<ScriptItem>>(`/scripts${sp({ status, channelId, isDemo, q: qDebounced, page, pageSize: 12 })}`),
  });

  return (
    <>
      <PageHead
        title="Roteiros"
        desc="Roteiros gerados pelos agentes com histórico de versões, gancho, narração, descrição, hashtags e cenas vinculadas ao storyboard."
        actions={<button className="btn" onClick={() => list.refetch()} disabled={list.isFetching}><RefreshCw size={14} className={list.isFetching ? 'spin' : ''} /> Atualizar</button>}
      />

      <SectionCard className="mb-16">
        <div className="filters">
          <Field label="Buscar" className="grow">
            <div style={{ position: 'relative', minWidth: 220 }}>
              <Search size={14} style={{ position: 'absolute', left: 10, top: 9, color: 'var(--dim)' }} />
              <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Título ou narração…" value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
          </Field>
          <Field label="Canal">
            <select className="select select-sm" value={channelId} onChange={(e) => setChannelId(e.target.value)}>
              <option value="">Todos</option>
              {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select>
          </Field>
          <Field label="Status">
            <select className="select select-sm" value={status} onChange={(e) => setStatus(e.target.value)}>
              <option value="">Todos</option>
              <option value="Draft">Rascunho</option>
              <option value="Approved">Aprovado</option>
              <option value="Rejected">Rejeitado</option>
              <option value="Used">Usado em produção</option>
            </select>
          </Field>
          <Field label="Origem">
            <select className="select select-sm" value={isDemo} onChange={(e) => setIsDemo(e.target.value)}>
              <option value="">Reais e demo</option>
              <option value="false">Somente reais</option>
              <option value="true">Somente demo</option>
            </select>
          </Field>
        </div>
      </SectionCard>

      <div className="card">
        {list.isLoading ? <LoadingBlock /> : list.isError ? <div className="card-body"><ErrorAlert error={list.error} onRetry={() => list.refetch()} /></div> : !list.data || list.data.items.length === 0 ? (
          <EmptyState icon={<FileText size={30} />} title="Nenhum roteiro encontrado">
            Os roteiros são gerados pelo Script Agent durante o pipeline. Inicie uma <Link to="/producao">nova produção</Link> ou ajuste os filtros.
          </EmptyState>
        ) : (
          <>
            <div className="table-wrap">
              <table className="tbl">
                <thead>
                  <tr><th>Título / pauta</th><th>Canal</th><th>Categoria</th><th>Status</th><th className="right">Versão</th><th className="right">Duração</th><th>Modelo</th><th>Produção</th><th className="right">Atualizado</th></tr>
                </thead>
                <tbody>
                  {list.data.items.map((s) => (
                    <tr key={s.id} className="clickable" onClick={() => navigate(`/roteiros/${s.id}`)}>
                      <td>
                        <div className="cell-main">{s.title} {s.isDemo && <DemoBadge small />}</div>
                        <div className="cell-sub truncate" style={{ maxWidth: 320 }}>{s.topicTitle}</div>
                      </td>
                      <td>{s.channelName || <span className="dim">—</span>}</td>
                      <td>{s.topicCategoryLabel || categoryLabel(s.topicCategory)}</td>
                      <td><StatusBadge status={s.status} label={SCRIPT_STATUS[s.status]?.label ?? s.status} tone={SCRIPT_STATUS[s.status]?.tone} /></td>
                      <td className="right mono">v{s.currentVersion}<div className="cell-sub">{s.narrationChars} caracteres · {s.scenesCount} cena(s)</div></td>
                      <td className="right mono">{fmtDuration(s.estimatedDurationSeconds)}</td>
                      <td><div className="cell-sub" style={{ marginTop: 0 }}>{s.llmProvider}/{s.model || 'padrão'}</div></td>
                      <td>
                        {s.production ? (
                          <Link to={`/producao/${s.production.id}`} onClick={(e) => e.stopPropagation()} className="chip">
                            {s.production.referenceCode}
                          </Link>
                        ) : <span className="dim">—</span>}
                      </td>
                      <td className="right nowrap muted">{fmtRelative(s.updatedAt)}<div className="cell-sub">{fmtDateTime(s.updatedAt)}</div></td>
                    </tr>
                  ))}
                </tbody>
              </table>
            </div>
            <Pagination page={list.data.page} totalPages={list.data.totalPages} total={list.data.total} pageSize={list.data.pageSize} onPage={setPage} />
          </>
        )}
      </div>
    </>
  );
}

// =======================================================================================
// Editor de roteiro
// =======================================================================================
export function RoteiroEditor() {
  const { id } = useParams();
  const qc = useQueryClient();
  const toast = useToast();
  const [tab, setTab] = useState('edit');
  const [busy, setBusy] = useState<string | null>(null);

  const q = useQuery({
    queryKey: ['script', id],
    queryFn: () => api<any>(`/scripts/${id}`),
    enabled: !!id,
  });

  const script = q.data?.script;
  const [title, setTitle] = useState('');
  const [hook, setHook] = useState('');
  const [narration, setNarration] = useState('');
  const [description, setDescription] = useState('');
  const [hashtags, setHashtags] = useState('');
  const [changeNote, setChangeNote] = useState('');

  useEffect(() => {
    if (!script) return;
    setTitle(script.title ?? '');
    setHook(script.hook ?? '');
    setNarration(script.narration ?? '');
    setDescription(script.description ?? '');
    setHashtags((script.hashtags ?? []).join(', '));
    setChangeNote('');
  }, [script?.id, script?.currentVersion]);

  const dirty = useMemo(() => {
    if (!script) return false;
    const tagsNow = hashtags.split(',').map((h) => h.trim().replace(/^#/, '')).filter(Boolean);
    const tagsOld: string[] = script.hashtags ?? [];
    return title !== (script.title ?? '') || hook !== (script.hook ?? '') || narration !== (script.narration ?? '')
      || description !== (script.description ?? '') || JSON.stringify(tagsNow) !== JSON.stringify(tagsOld);
  }, [script, title, hook, narration, description, hashtags]);

  const words = useMemo(() => narration.trim().split(/\s+/).filter(Boolean).length, [narration]);

  const invalidate = () => {
    qc.invalidateQueries({ queryKey: ['script', id] });
    qc.invalidateQueries({ queryKey: ['scripts'] });
    qc.invalidateQueries({ queryKey: ['storyboards'] });
  };

  const act = async (key: string, fn: () => Promise<any>) => {
    setBusy(key);
    try {
      const res = await fn();
      toast.push('success', res?.message || 'Roteiro atualizado.');
      invalidate();
      return res;
    } catch (err) {
      toast.push('error', errorMessage(err));
      return null;
    } finally {
      setBusy(null);
    }
  };

  const save = async (e: FormEvent) => {
    e.preventDefault();
    if (narration.trim().split(/\s+/).filter(Boolean).length < 10) { toast.push('error', 'A narração deve ter pelo menos 10 palavras.'); return; }
    const res = await act('save', () => api(`/scripts/${id}`, {
      method: 'PUT',
      body: {
        title: title.trim(), hook, narration, description,
        hashtags: hashtags.split(',').map((h) => h.trim()).filter(Boolean),
        changeNote: changeNote.trim() || null,
      },
    }));
    if (res?.warning) toast.push('info', res.warning);
  };

  if (q.isLoading) return <LoadingBlock label="Carregando roteiro…" />;
  if (q.isError) return <ErrorAlert error={q.error} onRetry={() => q.refetch()} />;
  const d = q.data;
  const prod = d.production;
  const research = d.research;

  return (
    <>
      <div className="flex items-center gap-8 mb-12 wrap">
        <Link to="/roteiros" className="btn btn-sm btn-ghost"><ArrowLeft size={14} /> Roteiros</Link>
        {prod && <Link to={`/producao/${prod.id}`} className="btn btn-sm btn-ghost"><Sparkles size={13} /> Produção {prod.referenceCode}</Link>}
        <Link to={`/storyboards/${d.script.id}`} className="btn btn-sm btn-ghost"><PanelsTopLeft size={13} /> Abrir storyboard</Link>
      </div>

      <PageHead
        title={<>{d.script.title} {d.script.isDemo && <DemoBadge />}</>}
        desc={<>{d.script.topicTitle || 'Sem pauta'} · {d.script.topicCategoryLabel || categoryLabel(d.script.topicCategory)} · canal <strong>{d.script.channelName}</strong> · versão atual <strong>v{d.script.currentVersion}</strong></>}
        actions={
          <>
            <StatusBadge status={d.script.status} label={SCRIPT_STATUS[d.script.status]?.label ?? d.script.status} tone={SCRIPT_STATUS[d.script.status]?.tone} />
            <button className="btn btn-sm" onClick={() => q.refetch()} disabled={q.isFetching}><RefreshCw size={13} className={q.isFetching ? 'spin' : ''} /> Atualizar</button>
            {d.script.status !== 'Used' && (
              <>
                <button className="btn btn-sm btn-primary" disabled={busy !== null || d.script.status === 'Approved'} onClick={() => act('approve', () => api(`/scripts/${id}/status`, { method: 'POST', body: { status: 'Approved' } })).then((r) => r && toast.push('success', 'Roteiro aprovado.'))}><CheckCircle2 size={13} /> Aprovar</button>
                <button className="btn btn-sm btn-danger" disabled={busy !== null || d.script.status === 'Rejected'} onClick={() => act('reject', () => api(`/scripts/${id}/status`, { method: 'POST', body: { status: 'Rejected' } })).then((r) => r && toast.push('success', 'Roteiro rejeitado.'))}><XCircle size={13} /> Rejeitar</button>
              </>
            )}
          </>
        }
      />

      {d.script.status === 'Used' && (
        <div className="alert alert-info mb-16"><AlertTriangle size={16} /><div><strong>Roteiro já usado em produção.</strong> Alterações aqui criam uma nova versão do roteiro, mas não regeneram automaticamente vídeos já renderizados. Para regenerar o vídeo com o texto novo, crie uma nova produção com a mesma pauta.</div></div>
      )}
      {prod && (
        <div className="card card-pad mb-16 flex items-center gap-12 wrap" style={{ padding: '11px 16px' }}>
          <Sparkles size={15} className="text-green" />
          <span style={{ fontSize: 13 }}>Última produção: <Link to={`/producao/${prod.id}`}><strong>{prod.referenceCode}</strong></Link></span>
          <StatusBadge status={prod.status} label={prod.statusLabel} />
          {prod.videoId && <Link to="/videos" className="chip"><ImageIcon size={11} /> vídeo {prod.videoCode} · QC {prod.videoQuality}</Link>}
          {prod.errorMessage && <span className="text-red" style={{ fontSize: 12 }}>{prod.failedStep}: {prod.errorMessage}</span>}
        </div>
      )}

      <div className="grid mb-16" style={{ gridTemplateColumns: 'minmax(0, 1.45fr) minmax(0, 1fr)', gap: 16 }}>
        <SectionCard
          title={<><FileText size={15} className="text-green" /> Editor do roteiro</>}
          subtitle={`Modelo: ${d.script.llmProvider}/${d.script.model || 'padrão'} · atualizado em ${fmtDateTime(d.script.updatedAt)}`}
          pad={false}
        >
          <div style={{ padding: '8px 16px 0' }}>
            <Tabs
              active={tab}
              onChange={setTab}
              tabs={[
                { id: 'edit', label: 'Edição' },
                { id: 'scenes', label: 'Cenas', count: d.scenes.length },
                { id: 'versions', label: 'Histórico de versões', count: d.versions.length },
              ]}
            />
          </div>
          <div className="card-body">
            {tab === 'edit' && (
              <form onSubmit={save}>
                <div className="flex flex-col gap-12">
                  <Field label="Título *" hint="Máximo de 220 caracteres.">
                    <input className="input" value={title} onChange={(e) => setTitle(e.target.value)} maxLength={220} required />
                  </Field>
                  <Field label="Gancho (primeiros segundos)" hint="Máximo de 1.200 caracteres. Evite termos sensacionalistas.">
                    <textarea className="textarea" rows={2} value={hook} onChange={(e) => setHook(e.target.value)} maxLength={1200} />
                  </Field>
                  <Field label={`Narração * — ${words} palavra(s) · ~${fmtSeconds(Math.round(words / 2.6))} estimados`} hint="Mínimo de 10 palavras. Termos sensacionalistas são bloqueados pela política editorial. A duração estimada é recalculada ao salvar.">
                    <textarea className="textarea" rows={14} value={narration} onChange={(e) => setNarration(e.target.value)} maxLength={12000} style={{ minHeight: 260, fontSize: 14, lineHeight: 1.7 }} />
                  </Field>
                  <Field label="Descrição da publicação" hint="Máximo de 2.500 caracteres.">
                    <textarea className="textarea" rows={3} value={description} onChange={(e) => setDescription(e.target.value)} maxLength={2500} />
                  </Field>
                  <Field label="Hashtags" hint="Separe por vírgulas ou espaço. O símbolo # é opcional; máximo de 15 hashtags únicas.">
                    <input className="input" value={hashtags} onChange={(e) => setHashtags(e.target.value)} placeholder="mistérios, história, curiosidades" />
                  </Field>
                  <div className="flex gap-6 wrap">
                    {hashtags.split(/[,\s]+/).map((h) => h.trim().replace(/^#/, '')).filter(Boolean).slice(0, 15).map((h) => <span className="chip" key={h}>#{h}</span>)}
                  </div>
                  <Field label="Nota da alteração (opcional)" hint="Registrada no histórico de versões (máximo 300 caracteres).">
                    <input className="input" value={changeNote} onChange={(e) => setChangeNote(e.target.value)} maxLength={300} placeholder="Ex.: ajuste do gancho e corte da narração" />
                  </Field>
                  <div className="flex items-center justify-between gap-12 wrap">
                    <span className="muted" style={{ fontSize: 12.5 }}>
                      {dirty ? 'Há alterações não salvas — salvar criará a versão v' + (d.script.currentVersion + 1) + '.' : 'Nenhuma alteração pendente.'}
                    </span>
                    <div className="flex gap-8">
                      <button type="button" className="btn" disabled={!dirty || busy !== null} onClick={() => {
                        setTitle(d.script.title ?? ''); setHook(d.script.hook ?? ''); setNarration(d.script.narration ?? '');
                        setDescription(d.script.description ?? ''); setHashtags((d.script.hashtags ?? []).join(', ')); setChangeNote('');
                      }}><Undo2 size={14} /> Descartar</button>
                      <button type="submit" className="btn btn-primary" disabled={!dirty || busy !== null}>
                        {busy === 'save' ? <span className="spinner" /> : <Save size={14} />} Salvar nova versão
                      </button>
                    </div>
                  </div>
                </div>
              </form>
            )}

            {tab === 'scenes' && (
              d.scenes.length === 0 ? <EmptyState icon={<ImageIcon size={28} />} title="Nenhuma cena gerada">As cenas são criadas na etapa de storyboard do pipeline.</EmptyState> : (
                <div className="flex flex-col gap-8">
                  {d.scenes.map((s: any) => (
                    <div key={s.id} className="flex gap-12" style={{ padding: '10px 0', borderBottom: '1px solid var(--line-soft)' }}>
                      {s.imageUrl ? <img src={apiUrl(s.imageUrl)} alt={`Cena ${s.number}`} style={{ width: 62, height: 110, objectFit: 'cover', borderRadius: 8, border: '1px solid var(--line)', flex: 'none' }} loading="lazy" />
                        : <div style={{ width: 62, height: 110, borderRadius: 8, background: '#08110f', border: '1px solid var(--line)', display: 'grid', placeItems: 'center', flex: 'none' }}><ImageIcon size={16} className="dim" /></div>}
                      <div className="grow">
                        <div className="flex items-center gap-8 wrap">
                          <span className="scene-num">CENA {String(s.number).padStart(2, '0')}</span>
                          <Badge tone="gray">{fmtDuration(s.durationSeconds)}</Badge>
                          <span className="dim mono" style={{ fontSize: 11 }}>{fmtSeconds(s.startSeconds)} → {fmtSeconds(s.endSeconds)}</span>
                          <Badge tone={s.status === 'ImageReady' ? 'green' : s.status === 'Failed' ? 'red' : 'gray'}>{s.status === 'ImageReady' ? 'imagem pronta' : s.status === 'Failed' ? 'falhou' : 'pendente'}</Badge>
                        </div>
                        <div style={{ fontWeight: 600, fontSize: 13, marginTop: 4 }}>{s.narrationExcerpt}</div>
                        <div className="cell-sub">{s.visualDescription}</div>
                        <div className="cell-sub">Movimento: {s.cameraMovement || '—'} · Transição: {s.transition || '—'}</div>
                        {s.narrationUrl && <audio controls preload="none" src={apiUrl(s.narrationUrl)} style={{ width: '100%', height: 30, marginTop: 6 }} />}
                      </div>
                    </div>
                  ))}
                  <Link to={`/storyboards/${d.script.id}`} className="btn btn-sm" style={{ alignSelf: 'flex-start' }}><PanelsTopLeft size={13} /> Editar no storyboard</Link>
                </div>
              )
            )}

            {tab === 'versions' && (
              d.versions.length === 0 ? <EmptyState icon={<History size={28} />} title="Nenhuma versão registrada" /> : (
                <div className="table-wrap">
                  <table className="tbl">
                    <thead><tr><th>Versão</th><th>Título</th><th>Nota</th><th>Autor</th><th className="right">Caracteres</th><th className="right">Data</th><th /></tr></thead>
                    <tbody>
                      {d.versions.map((v: any) => (
                        <tr key={v.id}>
                          <td><Badge tone={v.version === d.script.currentVersion ? 'green' : 'gray'}>v{v.version}{v.version === d.script.currentVersion ? ' · atual' : ''}</Badge></td>
                          <td><div className="cell-main">{v.title}</div></td>
                          <td style={{ maxWidth: 260 }}><div className="cell-sub" style={{ marginTop: 0, whiteSpace: 'normal' }}>{v.changeNote || '—'}</div></td>
                          <td>{v.author || '—'}</td>
                          <td className="right mono">{v.narrationChars}</td>
                          <td className="right nowrap muted">{fmtDateTime(v.createdAt)}</td>
                          <td className="right">
                            {v.version !== d.script.currentVersion && v.narrationChars > 0 && (
                              <button className="btn btn-sm btn-ghost" disabled={busy !== null} onClick={() => {
                                if (!window.confirm(`Restaurar a versão ${v.version}? O conteúdo atual será preservado no histórico e uma nova versão será criada.`)) return;
                                act(`restore-${v.version}`, () => api(`/scripts/${id}/restore/${v.version}`, { method: 'POST' }));
                              }}><RotateCcw size={12} /> Restaurar</button>
                            )}
                          </td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
              )
            )}
          </div>
        </SectionCard>

        <div className="flex flex-col gap-16">
          <SectionCard title={<><CheckCircle2 size={15} className="text-green" /> Resumo editorial</>}>
            <dl className="kv">
              <dt>Estimativa</dt><dd>{fmtDuration(d.script.estimatedDurationSeconds)} · <span className="dim">{words} palavra(s) na narração</span></dd>
              <dt>Pauta</dt><dd>{d.script.topicTitle || '—'}</dd>
              <dt>Pesquisa</dt><dd>{research ? <><Badge tone={research.reliabilityScore >= 60 ? 'green' : research.reliabilityScore >= 20 ? 'amber' : 'red'}>confiabilidade {research.reliabilityScore}/100</Badge> <span className="dim">{research.sources?.length ?? 0} fonte(s)</span></> : '—'}</dd>
              <dt>Provedores</dt><dd>{d.script.llmProvider} / {d.script.model || 'padrão'}</dd>
              <dt>Criado</dt><dd>{fmtDateTime(d.script.createdAt)}</dd>
              <dt>Atualizado</dt><dd>{fmtDateTime(d.script.updatedAt)}</dd>
            </dl>
          </SectionCard>

          {research && (
            <SectionCard title={<><Search size={15} className="text-green" /> Base de pesquisa</>} subtitle={`${research.searchProvider || 'busca'} → ${research.synthesisProvider || 'síntese'}`}>
              <p style={{ fontSize: 12.5, lineHeight: 1.6 }} className="muted">{research.summary || 'Sem resumo.'}</p>
              <div className="divider" />
              <div className="field-label mb-8">Fontes usadas ({research.sources?.length ?? 0})</div>
              {(research.sources ?? []).length === 0 && <div className="alert alert-warn" style={{ fontSize: 12 }}><AlertTriangle size={14} /><div>Nenhuma fonte registrada nesta pesquisa.</div></div>}
              {(research.sources ?? []).map((s: any) => (
                <div key={s.id} className="source-item" style={{ padding: '8px 0' }}>
                  <div className="grow">
                    <a href={s.url} target="_blank" rel="noreferrer" style={{ fontWeight: 600, fontSize: 12.5 }}>{s.title} <ExternalLink size={10} /></a>
                    <div className="cell-sub">{s.publisher || '—'} · confiabilidade {s.reliability}</div>
                  </div>
                </div>
              ))}
              {(research.claims ?? []).length > 0 && (
                <>
                  <div className="divider" />
                  <div className="field-label mb-8">Alegações ({research.claims.length})</div>
                  {research.claims.map((c: any, i: number) => (
                    <div key={i} className={`claim ${(c.kind || '').toLowerCase()}`}>
                      <Badge tone={c.kind === 'Fact' ? 'green' : c.kind === 'Hypothesis' ? 'blue' : c.kind === 'Legend' ? 'violet' : 'amber'}>{c.kindLabel || c.kind}</Badge>{' '}
                      {c.text}
                    </div>
                  ))}
                </>
              )}
            </SectionCard>
          )}
        </div>
      </div>
    </>
  );
}
