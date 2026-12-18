import { useEffect, useState, type FormEvent } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useMutation, useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, BookOpen, Check, CheckCircle2, ExternalLink, FileSearch, Pencil, Plus, RefreshCw, Search, ShieldCheck,
  Sparkles, Trash2, X, XCircle,
} from 'lucide-react';
import { api, errorMessage, type Paged } from '../lib/api';
import { fmtDateTime, fmtRelative } from '../lib/format';
import {
  Badge, CATEGORY_OPTIONS, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, Modal, PageHead, Pagination, SectionCard,
  StatusBadge, Tabs, categoryLabel, useToast,
} from '../components/ui';
import { ResearchPanel } from './Producao';

type Channel = { id: string; name: string };

type ResearchItem = {
  id: string; topicId: string; topicTitle: string; topicCategory: string; topicCategoryLabel: string; summary: string;
  reliabilityScore: number; status: string; searchProvider: string; synthesisProvider: string; isDemo: boolean;
  createdAt: string; accessedAt: string | null; sourcesCount: number; claimsCount: number; factsCount: number;
  hypothesesCount: number; legendsCount: number; speculationsCount: number;
};
type TopicItem = {
  id: string; title: string; summary: string; category: string; categoryLabel: string; keywords: string[];
  editorialScore: number; narrativePotential: number; status: string; statusLabel: string; isDemo: boolean;
  channelId: string | null; channelName: string | null; createdAt: string; updatedAt: string; usedAt: string | null;
  research: { id: string; reliabilityScore: number; status: string; searchProvider: string; synthesisProvider: string; isDemo: boolean; sourcesCount: number } | null;
};

const RESEARCH_STATUS: Record<string, { label: string; tone: 'green' | 'red' | 'blue' }> = {
  Draft: { label: 'Rascunho', tone: 'blue' },
  Approved: { label: 'Aprovada', tone: 'green' },
  Rejected: { label: 'Rejeitada', tone: 'red' },
};
const TOPIC_STATUS: Record<string, { label: string; tone: 'green' | 'red' | 'blue' | 'gray' }> = {
  Proposed: { label: 'Proposta', tone: 'blue' },
  Approved: { label: 'Aprovada', tone: 'green' },
  Rejected: { label: 'Rejeitada', tone: 'red' },
  Used: { label: 'Usada em produção', tone: 'gray' },
};

function sp(params: Record<string, unknown>) {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') q.set(k, String(v));
  const s = q.toString();
  return s ? `?${s}` : '';
}

export default function Pesquisas() {
  const [tab, setTab] = useState<'researches' | 'topics'>('researches');
  const [editTopic, setEditTopic] = useState<TopicItem | 'new' | null>(null);

  return (
    <>
      <PageHead
        title="Pesquisas e pautas"
        desc="Fontes verificáveis, alegações classificadas (fato, hipótese, lenda, especulação) e pautas editoriais. O NEXUS não inventa fatos nem fontes."
        actions={<button className="btn btn-primary" onClick={() => setEditTopic('new')}><Plus size={14} /> Nova pauta</button>}
      />
      <div className="card">
        <div style={{ padding: '8px 16px 0' }}>
          <Tabs
            active={tab}
            onChange={(t) => setTab(t as 'researches' | 'topics')}
            tabs={[{ id: 'researches', label: <><FileSearch size={14} /> Pesquisas</> }, { id: 'topics', label: <><BookOpen size={14} /> Pautas</> }]}
          />
        </div>
        {tab === 'researches' ? <ResearchesTab /> : <TopicsTab onEdit={setEditTopic} />}
      </div>
      <ResearchDetail />
      <TopicModal topic={editTopic} onClose={() => setEditTopic(null)} />
    </>
  );
}

// ---------------------------------------------------------------------------------------
function ResearchesTab() {
  const navigate = useNavigate();
  const [status, setStatus] = useState('');
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [isDemo, setIsDemo] = useState('');
  const [page, setPage] = useState(1);
  useEffect(() => { const t = window.setTimeout(() => { setQDebounced(q); setPage(1); }, 350); return () => window.clearTimeout(t); }, [q]);
  useEffect(() => { setPage(1); }, [status, isDemo]);

  const list = useQuery({
    queryKey: ['researches', { status, q: qDebounced, isDemo, page }],
    queryFn: () => api<Paged<ResearchItem>>(`/researches${sp({ status, q: qDebounced, isDemo, page, pageSize: 12 })}`),
  });

  return (
    <>
      <div className="card-body" style={{ paddingBottom: 12 }}>
        <div className="filters">
          <Field label="Buscar" className="grow">
            <div style={{ position: 'relative', minWidth: 220 }}>
              <Search size={14} style={{ position: 'absolute', left: 10, top: 9, color: 'var(--dim)' }} />
              <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Título da pauta ou resumo…" value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
          </Field>
          <Field label="Status">
            <select className="select select-sm" value={status} onChange={(e) => setStatus(e.target.value)}>
              <option value="">Todos</option>
              <option value="Draft">Rascunho</option>
              <option value="Approved">Aprovada</option>
              <option value="Rejected">Rejeitada</option>
            </select>
          </Field>
          <Field label="Origem">
            <select className="select select-sm" value={isDemo} onChange={(e) => setIsDemo(e.target.value)}>
              <option value="">Reais e demo</option>
              <option value="false">Somente reais</option>
              <option value="true">Somente demo</option>
            </select>
          </Field>
          <button className="btn btn-sm" onClick={() => list.refetch()} disabled={list.isFetching}><RefreshCw size={13} className={list.isFetching ? 'spin' : ''} /> Atualizar</button>
        </div>
      </div>
      {list.isLoading ? <LoadingBlock /> : list.isError ? <div className="card-body"><ErrorAlert error={list.error} onRetry={() => list.refetch()} /></div> : !list.data || list.data.items.length === 0 ? (
        <EmptyState icon={<FileSearch size={30} />} title="Nenhuma pesquisa encontrada">
          As pesquisas são criadas automaticamente pelo Research Agent durante o pipeline. Ajuste os filtros ou inicie uma <Link to="/producao">nova produção</Link>.
        </EmptyState>
      ) : (
        <>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr><th>Pauta</th><th>Confiabilidade</th><th>Alegações</th><th>Fontes</th><th>Provedores</th><th>Status</th><th className="right">Criada</th></tr>
              </thead>
              <tbody>
                {list.data.items.map((r) => (
                  <tr key={r.id} className="clickable" onClick={() => navigate(`/pesquisas/${r.id}`)}>
                    <td>
                      <div className="cell-main">{r.topicTitle} {r.isDemo && <DemoBadge small />}</div>
                      <div className="cell-sub truncate" style={{ maxWidth: 360 }}>{r.summary || 'Sem resumo'}</div>
                    </td>
                    <td style={{ minWidth: 130 }}>
                      <Badge tone={r.reliabilityScore >= 60 ? 'green' : r.reliabilityScore >= 20 ? 'amber' : 'red'}>{r.reliabilityScore}/100</Badge>
                      <div className="cell-sub">{r.topicCategoryLabel || categoryLabel(r.topicCategory)}</div>
                    </td>
                    <td>
                      <div className="flex gap-4 wrap">
                        {r.factsCount > 0 && <Badge tone="green">{r.factsCount} fato(s)</Badge>}
                        {r.hypothesesCount > 0 && <Badge tone="blue">{r.hypothesesCount} hip.</Badge>}
                        {r.legendsCount > 0 && <Badge tone="violet">{r.legendsCount} lenda(s)</Badge>}
                        {r.speculationsCount > 0 && <Badge tone="amber">{r.speculationsCount} espec.</Badge>}
                        {r.claimsCount === 0 && <span className="dim">—</span>}
                      </div>
                    </td>
                    <td><Badge tone={r.sourcesCount > 0 ? 'gray' : 'red'}>{r.sourcesCount} fonte(s)</Badge></td>
                    <td><div className="cell-sub" style={{ marginTop: 0 }}>busca: <strong style={{ color: 'var(--text-2)' }}>{r.searchProvider || '—'}</strong></div><div className="cell-sub">síntese: {r.synthesisProvider || '—'}</div></td>
                    <td><StatusBadge status={r.status} label={RESEARCH_STATUS[r.status]?.label ?? r.status} tone={RESEARCH_STATUS[r.status]?.tone} /></td>
                    <td className="right nowrap muted">{fmtRelative(r.createdAt)}<div className="cell-sub">{fmtDateTime(r.createdAt)}</div></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <Pagination page={list.data.page} totalPages={list.data.totalPages} total={list.data.total} pageSize={list.data.pageSize} onPage={setPage} />
        </>
      )}
    </>
  );
}

// ---------------------------------------------------------------------------------------
function ResearchDetail() {
  const { id } = useParams();
  const navigate = useNavigate();
  const qc = useQueryClient();
  const toast = useToast();
  const [summary, setSummary] = useState('');
  const [busy, setBusy] = useState<string | null>(null);

  const detail = useQuery({
    queryKey: ['research', id],
    queryFn: () => api<{ research: any; topic: any; productions: any[] }>(`/researches/${id}`),
    enabled: !!id,
  });

  useEffect(() => {
    if (detail.data?.research) setSummary(detail.data.research.summary ?? '');
  }, [detail.data?.research?.id]);

  if (!id) return null;

  const r = detail.data?.research;
  const topic = detail.data?.topic;

  const act = async (key: string, fn: () => Promise<any>) => {
    setBusy(key);
    try {
      const res = await fn();
      toast.push('success', res?.message || 'Pesquisa atualizada.');
      qc.invalidateQueries({ queryKey: ['research', id] });
      qc.invalidateQueries({ queryKey: ['researches'] });
      qc.invalidateQueries({ queryKey: ['topics'] });
      qc.invalidateQueries({ queryKey: ['topic'] });
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setBusy(null);
    }
  };

  const setStatus = (status: string) => act(`st-${status}`, () => api(`/researches/${id}`, { method: 'PATCH', body: { status } }));
  const saveSummary = (e: FormEvent) => {
    e.preventDefault();
    act('summary', () => api(`/researches/${id}`, { method: 'PATCH', body: { summary: summary.trim() } }));
  };

  return (
    <Modal
      open={!!id}
      onClose={() => navigate('/pesquisas')}
      size="xwide"
      title={r ? <span className="flex items-center gap-8 wrap">Pesquisa · {detail.data?.topic?.title ?? 'Pauta'} {r.isDemo && <DemoBadge />}</span> : 'Pesquisa'}
    >
      {detail.isLoading ? <LoadingBlock label="Carregando pesquisa…" /> : detail.isError ? <ErrorAlert error={detail.error} onRetry={() => detail.refetch()} /> : !r ? null : (
        <>
          <div className="flex items-center gap-8 wrap mb-16">
            <Badge tone={r.reliabilityScore >= 60 ? 'green' : r.reliabilityScore >= 20 ? 'amber' : 'red'}>Confiabilidade {r.reliabilityScore}/100</Badge>
            <StatusBadge status={r.status} label={RESEARCH_STATUS[r.status]?.label ?? r.status} tone={RESEARCH_STATUS[r.status]?.tone} />
            <span className="muted" style={{ fontSize: 12 }}>busca: {r.searchProvider} · síntese: {r.synthesisProvider} · {fmtDateTime(r.createdAt)}</span>
            <div className="grow" />
            <button className="btn btn-sm" disabled={busy !== null || r.status === 'Approved'} onClick={() => setStatus('Approved')}><CheckCircle2 size={13} /> Aprovar</button>
            <button className="btn btn-sm btn-danger" disabled={busy !== null || r.status === 'Rejected'} onClick={() => setStatus('Rejected')}><XCircle size={13} /> Rejeitar</button>
          </div>

          {r.status === 'Approved' && r.reliabilityScore < 20 && (
            <div className="alert alert-warn mb-12"><AlertTriangle size={15} /><div>A pesquisa tem confiabilidade inferior a 20 — ao salvar qualquer alteração o servidor pode recusar a aprovação sem fontes confiáveis.</div></div>
          )}

          <Tabs
            active="content"
            onChange={() => undefined}
            tabs={[
              { id: 'content', label: 'Conteúdo, alegações e fontes' },
            ]}
          />
          <ResearchPanel research={r} />

          <div className="divider" />
          <form onSubmit={saveSummary}>
            <Field label="Editar resumo da pesquisa (sincroniza a pauta quando ainda não há roteiro)" hint="Máximo de 4.000 caracteres.">
              <textarea className="textarea" rows={4} value={summary} onChange={(e) => setSummary(e.target.value)} />
            </Field>
            <div className="flex gap-8 mt-8 items-center wrap">
              <button type="submit" className="btn btn-sm btn-primary" disabled={busy !== null || summary.trim() === (r.summary ?? '') || summary.trim().length === 0}>{busy === 'summary' ? <span className="spinner" /> : <Check size={13} />} Salvar resumo</button>
              {detail.data?.topic?.summary && detail.data.topic.summary !== summary.trim() && <span className="dim" style={{ fontSize: 12 }}>O resumo será sincronizado à pauta.</span>}
            </div>
          </form>

          <div className="divider" />
          <div className="flex items-center justify-between gap-8 wrap">
            <div className="muted" style={{ fontSize: 12.5 }}>
              {topic ? <>Pauta: <strong style={{ color: 'var(--text-2)' }}>{topic.title}</strong> · {topic.categoryLabel} · status {TOPIC_STATUS[topic.status]?.label ?? topic.status} · score editorial {topic.editorialScore} · potencial narrativo {topic.narrativePotential}</> : 'Sem pauta vinculada.'}
            </div>
            <button className="btn btn-sm" onClick={() => { qc.invalidateQueries({ queryKey: ['research', id] }); detail.refetch(); }} disabled={detail.isFetching}><RefreshCw size={13} /></button>
          </div>

          {detail.data && detail.data.productions.length > 0 && (
            <div className="mt-12">
              <div className="field-label mb-8">Produções geradas a partir desta pesquisa</div>
              <div className="flex gap-8 wrap">
                {detail.data.productions.map((p) => (
                  <Link key={p.id} to={`/producao/${p.id}`} className="chip" onClick={() => navigate('/pesquisas')}>
                    <Sparkles size={11} /> {p.referenceCode} {p.isDemo && '[DEMO]'}
                  </Link>
                ))}
              </div>
            </div>
          )}
        </>
      )}
    </Modal>
  );
}

// ---------------------------------------------------------------------------------------
function TopicsTab({ onEdit }: { onEdit: (t: TopicItem | 'new') => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [status, setStatus] = useState('');
  const [category, setCategory] = useState('');
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [isDemo, setIsDemo] = useState('');
  const [page, setPage] = useState(1);
  const navigate = useNavigate();
  useEffect(() => { const t = window.setTimeout(() => { setQDebounced(q); setPage(1); }, 350); return () => window.clearTimeout(t); }, [q]);
  useEffect(() => { setPage(1); }, [status, category, isDemo]);

  const list = useQuery({
    queryKey: ['topics', { status, category, q: qDebounced, isDemo, page }],
    queryFn: () => api<Paged<TopicItem>>(`/topics${sp({ status, category, q: qDebounced, isDemo, page, pageSize: 12 })}`),
  });

  const remove = async (t: TopicItem) => {
    if (!window.confirm(`Excluir a pauta "${t.title}"? Pautas com pesquisa, roteiro ou produção não podem ser excluídas.`)) return;
    try {
      const res = await api<{ message: string }>(`/topics/${t.id}`, { method: 'DELETE' });
      toast.push('success', res.message);
      qc.invalidateQueries({ queryKey: ['topics'] });
    } catch (err) {
      toast.push('error', errorMessage(err));
    }
  };

  const openResearch = async (t: TopicItem) => {
    if (t.research?.id) {
      navigate(`/pesquisas/${t.research.id}`);
      return;
    }
    // Sem pesquisa ainda: abre a pauta somente leitura de produção? Não — busca detalhe da pauta.
    try {
      const d = await api<any>(`/topics/${t.id}`);
      if (d.research?.id) navigate(`/pesquisas/${d.research.id}`);
      else toast.push('info', 'Esta pauta ainda não possui pesquisa. Ela será pesquisada quando entrar em uma produção.');
    } catch (err) {
      toast.push('error', errorMessage(err));
    }
  };

  return (
    <>
      <div className="card-body" style={{ paddingBottom: 12 }}>
        <div className="filters">
          <Field label="Buscar" className="grow">
            <div style={{ position: 'relative', minWidth: 220 }}>
              <Search size={14} style={{ position: 'absolute', left: 10, top: 9, color: 'var(--dim)' }} />
              <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Título ou resumo da pauta…" value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
          </Field>
          <Field label="Status">
            <select className="select select-sm" value={status} onChange={(e) => setStatus(e.target.value)}>
              <option value="">Todos</option>
              <option value="Proposed">Proposta</option>
              <option value="Approved">Aprovada</option>
              <option value="Rejected">Rejeitada</option>
              <option value="Used">Usada em produção</option>
            </select>
          </Field>
          <Field label="Categoria">
            <select className="select select-sm" value={category} onChange={(e) => setCategory(e.target.value)}>
              <option value="">Todas</option>
              {CATEGORY_OPTIONS.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
            </select>
          </Field>
          <Field label="Origem">
            <select className="select select-sm" value={isDemo} onChange={(e) => setIsDemo(e.target.value)}>
              <option value="">Reais e demo</option>
              <option value="false">Somente reais</option>
              <option value="true">Somente demo</option>
            </select>
          </Field>
          <button className="btn btn-sm" onClick={() => list.refetch()} disabled={list.isFetching}><RefreshCw size={13} className={list.isFetching ? 'spin' : ''} /> Atualizar</button>
        </div>
      </div>
      {list.isLoading ? <LoadingBlock /> : list.isError ? <div className="card-body"><ErrorAlert error={list.error} onRetry={() => list.refetch()} /></div> : !list.data || list.data.items.length === 0 ? (
        <EmptyState icon={<BookOpen size={30} />} title="Nenhuma pauta cadastrada">
          Crie uma pauta manualmente em “Nova pauta” ou deixe o Research Agent escolher automaticamente ao iniciar uma produção.
        </EmptyState>
      ) : (
        <>
          <div className="table-wrap">
            <table className="tbl">
              <thead>
                <tr><th>Pauta</th><th>Categoria</th><th>Status</th><th className="right">Score editorial</th><th>Pesquisa</th><th>Canal</th><th className="right">Criada</th><th className="right">Ações</th></tr>
              </thead>
              <tbody>
                {list.data.items.map((t) => (
                  <tr key={t.id}>
                    <td>
                      <div className="cell-main">{t.title} {t.isDemo && <DemoBadge small />}</div>
                      <div className="cell-sub truncate" style={{ maxWidth: 340 }}>{t.summary || 'Sem resumo'}</div>
                      {t.keywords.length > 0 && <div className="flex gap-4 wrap mt-4">{t.keywords.slice(0, 5).map((k) => <span className="chip" key={k}>{k}</span>)}</div>}
                    </td>
                    <td>{t.categoryLabel || categoryLabel(t.category)}</td>
                    <td><StatusBadge status={t.status} label={TOPIC_STATUS[t.status]?.label ?? t.statusLabel} tone={TOPIC_STATUS[t.status]?.tone} /></td>
                    <td className="right mono">{t.editorialScore}<div className="cell-sub">narrativa {t.narrativePotential}</div></td>
                    <td>
                      {t.research ? (
                        <button className="btn btn-sm btn-ghost" onClick={() => openResearch(t)} title="Abrir pesquisa">
                          <Badge tone={t.research.reliabilityScore >= 60 ? 'green' : t.research.reliabilityScore >= 20 ? 'amber' : 'red'}>{t.research.reliabilityScore}/100</Badge>
                          <span className="dim" style={{ fontSize: 11.5 }}>{t.research.sourcesCount} fonte(s)</span>
                        </button>
                      ) : <span className="dim">sem pesquisa</span>}
                    </td>
                    <td>{t.channelName || <span className="dim">—</span>}</td>
                    <td className="right nowrap muted">{fmtRelative(t.createdAt)}<div className="cell-sub">{fmtDateTime(t.createdAt)}</div></td>
                    <td className="right nowrap">
                      <button className="btn btn-sm btn-ghost btn-icon" title="Editar pauta" onClick={() => onEdit(t)}><Pencil size={13} /></button>
                      <button className="btn btn-sm btn-ghost btn-icon" title="Excluir pauta" onClick={() => remove(t)} disabled={t.status === 'Used'}><Trash2 size={13} /></button>
                    </td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
          <Pagination page={list.data.page} totalPages={list.data.totalPages} total={list.data.total} pageSize={list.data.pageSize} onPage={setPage} />
        </>
      )}
    </>
  );
}

// ---------------------------------------------------------------------------------------
function TopicModal({ topic, onClose }: { topic: TopicItem | 'new' | null; onClose: () => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const isNew = topic === 'new';
  const existing = topic && topic !== 'new' ? topic : null;

  const [title, setTitle] = useState('');
  const [summary, setSummary] = useState('');
  const [category, setCategory] = useState('Mystery');
  const [keywords, setKeywords] = useState('');
  const [status, setStatus] = useState('Proposed');
  const [channelId, setChannelId] = useState('');

  useEffect(() => {
    if (!topic) return;
    if (topic === 'new') {
      setTitle(''); setSummary(''); setCategory('Mystery'); setKeywords(''); setStatus('Proposed'); setChannelId('');
    } else {
      setTitle(topic.title); setSummary(topic.summary ?? ''); setCategory(topic.category); setKeywords((topic.keywords ?? []).join(', '));
      setStatus(topic.status === 'Used' ? 'Approved' : topic.status); setChannelId(topic.channelId ?? '');
    }
  }, [topic]);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels'), enabled: isNew });

  const save = useMutation({
    mutationFn: () => {
      const tags = keywords.split(',').map((k) => k.trim()).filter(Boolean);
      if (isNew) {
        return api('/topics', { method: 'POST', body: { title: title.trim(), summary: summary.trim() || null, category, keywords: tags, channelId: channelId || null } });
      }
      return api(`/topics/${existing!.id}`, {
        method: 'PATCH',
        body: {
          title: title.trim(), summary: summary.trim(), category, keywords: tags,
          ...(existing!.status === 'Used' ? {} : { status }),
        },
      });
    },
    onSuccess: () => {
      toast.push('success', isNew ? 'Pauta criada.' : 'Pauta atualizada.');
      qc.invalidateQueries({ queryKey: ['topics'] });
      qc.invalidateQueries({ queryKey: ['research'] });
      onClose();
    },
    onError: (err) => toast.push('error', errorMessage(err)),
  });

  const submit = (e: FormEvent) => {
    e.preventDefault();
    if (title.trim().length < 3) { toast.push('error', 'Informe um título com pelo menos 3 caracteres.'); return; }
    save.mutate();
  };

  return (
    <Modal
      open={!!topic}
      onClose={onClose}
      title={isNew ? <span className="flex items-center gap-8"><Plus size={16} className="text-green" /> Nova pauta</span> : <span className="flex items-center gap-8"><Pencil size={15} className="text-green" /> Editar pauta</span>}
      footer={
        <>
          <button className="btn" onClick={onClose} type="button">Cancelar</button>
          <button className="btn btn-primary" type="submit" form="topic-form" disabled={save.isPending}>
            {save.isPending ? <span className="spinner" /> : <Check size={14} />} {isNew ? 'Criar pauta' : 'Salvar alterações'}
          </button>
        </>
      }
    >
      <form id="topic-form" onSubmit={submit} className="form-grid">
        <Field label="Título *" className="span-2" hint="Títulos duplicados (normalizados) são bloqueados.">
          <input className="input" value={title} onChange={(e) => setTitle(e.target.value)} maxLength={200} required autoFocus placeholder="Ex.: O mistério do Sinal Wow" />
        </Field>
        <Field label="Categoria">
          <select className="select" value={category} onChange={(e) => setCategory(e.target.value)}>
            {CATEGORY_OPTIONS.map((c) => <option key={c.value} value={c.value}>{c.label}</option>)}
          </select>
        </Field>
        {isNew ? (
          <Field label="Canal (opcional)">
            <select className="select" value={channelId} onChange={(e) => setChannelId(e.target.value)}>
              <option value="">Sem canal específico</option>
              {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
            </select>
          </Field>
        ) : (
          <Field label="Status" hint={existing?.status === 'Used' ? 'Pauta usada em produção não pode ter o status alterado manualmente.' : 'Aprovar aqui não substitui a aprovação da pesquisa.'}>
            <select className="select" value={status} onChange={(e) => setStatus(e.target.value)} disabled={existing?.status === 'Used'}>
              <option value="Proposed">Proposta</option>
              <option value="Approved">Aprovada</option>
              <option value="Rejected">Rejeitada</option>
            </select>
          </Field>
        )}
        <Field label="Palavras-chave" className="span-2" hint="Separe por vírgulas (máximo 12).">
          <input className="input" value={keywords} onChange={(e) => setKeywords(e.target.value)} placeholder="sinal wow, radioastronomia, mistério" />
        </Field>
        <Field label="Resumo / ângulo editorial" className="span-2" hint="Opcional na criação. Se vazio, o Research Agent desenvolve a pesquisa.">
          <textarea className="textarea" rows={4} value={summary} onChange={(e) => setSummary(e.target.value)} maxLength={4000} />
        </Field>
      </form>
    </Modal>
  );
}
