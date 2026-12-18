import { useEffect, useMemo, useState } from 'react';
import { Link, useNavigate, useParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, ArrowLeft, Check, Clock, Film, Image as ImageIcon, PanelsTopLeft, RefreshCw, Save, Search, Sparkles,
  Undo2, Volume2,
} from 'lucide-react';
import { api, apiUrl, errorMessage, type Paged } from '../lib/api';
import { fmtDateTime, fmtDuration, fmtRelative, fmtSeconds } from '../lib/format';
import {
  Badge, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, PageHead, Pagination, ProgressBar, SectionCard, StatusBadge,
  categoryLabel, useToast,
} from '../components/ui';

type Channel = { id: string; name: string };
type StoryboardItem = {
  scriptId: string; scriptTitle: string; channelId: string; channelName: string; topicCategory: string; topicCategoryLabel: string;
  status: string; isDemo: boolean; updatedAt: string; sceneCount: number; imagesReady: number; narrationsReady: number;
  totalDurationSeconds: number;
  production: { id: string; referenceCode: string; status: string; statusLabel: string; progress: number; isDemo: boolean } | null;
};

const MOVE_LABEL: Record<string, string> = { 'zoom-in': 'Zoom in', 'zoom-out': 'Zoom out', 'pan-left': 'Pan à esquerda', 'pan-right': 'Pan à direita', 'pan-up': 'Pan para cima', 'pan-down': 'Pan para baixo' };
const TRANSITION_LABEL: Record<string, string> = { fade: 'Fade', cut: 'Corte seco', slide: 'Slide', wipe: 'Wipe', zoom: 'Zoom' };

function sp(params: Record<string, unknown>) {
  const q = new URLSearchParams();
  for (const [k, v] of Object.entries(params)) if (v !== undefined && v !== null && v !== '') q.set(k, String(v));
  const s = q.toString();
  return s ? `?${s}` : '';
}

export default function Storyboards() {
  const navigate = useNavigate();
  const [q, setQ] = useState('');
  const [qDebounced, setQDebounced] = useState('');
  const [channelId, setChannelId] = useState('');
  const [isDemo, setIsDemo] = useState('');
  const [page, setPage] = useState(1);
  useEffect(() => { const t = window.setTimeout(() => { setQDebounced(q); setPage(1); }, 350); return () => window.clearTimeout(t); }, [q]);
  useEffect(() => { setPage(1); }, [channelId, isDemo]);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels') });
  const list = useQuery({
    queryKey: ['storyboards', { q: qDebounced, channelId, isDemo, page }],
    queryFn: () => api<Paged<StoryboardItem>>(`/storyboards${sp({ q: qDebounced, channelId, isDemo, page, pageSize: 12 })}`),
  });

  return (
    <>
      <PageHead
        title="Storyboards"
        desc="Planejamento visual cena a cena: duração, narração, descrição visual, prompt de imagem, movimento de câmera, transição, imagens e áudios gerados."
        actions={<button className="btn" onClick={() => list.refetch()} disabled={list.isFetching}><RefreshCw size={14} className={list.isFetching ? 'spin' : ''} /> Atualizar</button>}
      />

      <SectionCard className="mb-16">
        <div className="filters">
          <Field label="Buscar" className="grow">
            <div style={{ position: 'relative', minWidth: 220 }}>
              <Search size={14} style={{ position: 'absolute', left: 10, top: 9, color: 'var(--dim)' }} />
              <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Título do roteiro…" value={q} onChange={(e) => setQ(e.target.value)} />
            </div>
          </Field>
          <Field label="Canal">
            <select className="select select-sm" value={channelId} onChange={(e) => setChannelId(e.target.value)}>
              <option value="">Todos</option>
              {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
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

      {list.isLoading ? <LoadingBlock /> : list.isError ? <ErrorAlert error={list.error} onRetry={() => list.refetch()} /> : !list.data || list.data.items.length === 0 ? (
        <div className="card"><EmptyState icon={<PanelsTopLeft size={30} />} title="Nenhum storyboard encontrado">
          Os storyboards são criados pelo Art Director Agent durante o pipeline. Inicie uma <Link to="/producao">nova produção</Link>.
        </EmptyState></div>
      ) : (
        <>
          <div className="grid grid-2" style={{ gap: 14 }}>
            {list.data.items.map((s) => (
              <article key={s.scriptId} className="card card-pad" style={{ padding: 16, cursor: 'pointer' }} onClick={() => navigate(`/storyboards/${s.scriptId}`)}>
                <div className="flex items-start justify-between gap-12">
                  <div className="grow">
                    <div className="flex items-center gap-8 wrap">
                      <Badge tone="gray"><PanelsTopLeft size={11} /> storyboard</Badge>
                      {s.isDemo && <DemoBadge small />}
                      {s.production && <StatusBadge status={s.production.status} label={s.production.statusLabel} />}
                    </div>
                    <div style={{ fontWeight: 700, fontSize: 15, marginTop: 8 }}>{s.scriptTitle}</div>
                    <div className="cell-sub">{s.channelName || '—'} · {s.topicCategoryLabel || categoryLabel(s.topicCategory)} · atualizado {fmtRelative(s.updatedAt)}</div>
                  </div>
                  <Link to={`/storyboards/${s.scriptId}`} className="btn btn-sm">Abrir</Link>
                </div>
                <div className="grid grid-4 mt-12" style={{ gap: 8 }}>
                  <div className="reco" style={{ padding: '8px 10px' }}><div className="stat-label">Cenas</div><div style={{ fontWeight: 800, fontSize: 17 }}>{s.sceneCount}</div></div>
                  <div className="reco" style={{ padding: '8px 10px' }}><div className="stat-label">Duração</div><div style={{ fontWeight: 800, fontSize: 17 }}>{fmtDuration(s.totalDurationSeconds)}</div></div>
                  <div className="reco" style={{ padding: '8px 10px' }}><div className="stat-label">Imagens</div><div style={{ fontWeight: 800, fontSize: 17, color: s.imagesReady === s.sceneCount && s.sceneCount > 0 ? 'var(--green)' : 'var(--amber)' }}>{s.imagesReady}/{s.sceneCount}</div></div>
                  <div className="reco" style={{ padding: '8px 10px' }}><div className="stat-label">Narrações</div><div style={{ fontWeight: 800, fontSize: 17, color: s.narrationsReady === s.sceneCount && s.sceneCount > 0 ? 'var(--green)' : 'var(--amber)' }}>{s.narrationsReady}/{s.sceneCount}</div></div>
                </div>
                {s.production && (
                  <div className="mt-12">
                    <div className="flex items-center justify-between" style={{ fontSize: 12 }}>
                      <span className="muted">Produção <strong style={{ color: 'var(--text-2)' }}>{s.production.referenceCode}</strong></span>
                      <span className="mono">{Math.round(s.production.progress)}%</span>
                    </div>
                    <div className="mt-4"><ProgressBar value={s.production.progress} striped={!['Published', 'Failed', 'Cancelled', 'ReadyToPublish'].includes(s.production.status)} /></div>
                  </div>
                )}
              </article>
            ))}
          </div>
          <div className="card mt-16">
            <Pagination page={list.data.page} totalPages={list.data.totalPages} total={list.data.total} pageSize={list.data.pageSize} onPage={setPage} />
          </div>
        </>
      )}
    </>
  );
}

// =======================================================================================
// Editor de storyboard
// =======================================================================================
type Scene = {
  id: string; number: number; narrationExcerpt: string; durationSeconds: number; startSeconds: number; endSeconds: number;
  visualDescription: string; imagePrompt: string; cameraMovement: string; transition: string; effectsJson?: string | null;
  status: string; image: any | null; narration: any | null; updatedAt?: string;
};

export function StoryboardEditor() {
  const { scriptId } = useParams();
  const qc = useQueryClient();
  const toast = useToast();

  const q = useQuery({
    queryKey: ['storyboard', scriptId],
    queryFn: () => api<any>(`/storyboards/${scriptId}`),
    enabled: !!scriptId,
  });

  const invalidate = () => {
    qc.invalidateQueries({ queryKey: ['storyboard', scriptId] });
    qc.invalidateQueries({ queryKey: ['storyboards'] });
    qc.invalidateQueries({ queryKey: ['script', scriptId] });
  };

  if (q.isLoading) return <LoadingBlock label="Carregando storyboard…" />;
  if (q.isError) return <ErrorAlert error={q.error} onRetry={() => q.refetch()} />;
  const d = q.data;
  const scenes: Scene[] = d.scenes ?? [];
  const total = scenes.reduce((acc, s) => acc + (s.durationSeconds || 0), 0);
  const prod = d.production;

  return (
    <>
      <div className="flex items-center gap-8 mb-12 wrap">
        <Link to="/storyboards" className="btn btn-sm btn-ghost"><ArrowLeft size={14} /> Storyboards</Link>
        <Link to={`/roteiros/${d.script.id}`} className="btn btn-sm btn-ghost">Roteiro</Link>
        {prod && <Link to={`/producao/${prod.id}`} className="btn btn-sm btn-ghost"><Sparkles size={13} /> Produção {prod.referenceCode}</Link>}
      </div>

      <PageHead
        title={<>{d.script.title} {d.script.isDemo && <DemoBadge />}</>}
        desc={<>{d.script.topicTitle || 'Sem pauta'} · {d.script.topicCategoryLabel || categoryLabel(d.script.topicCategory)} · canal <strong>{d.script.channelName}</strong> · {scenes.length} cena(s) · duração total <strong>{fmtDuration(total)}</strong></>}
        actions={
          <>
            {prod && <StatusBadge status={prod.status} label={prod.statusLabel} />}
            <button className="btn btn-sm" onClick={() => q.refetch()} disabled={q.isFetching}><RefreshCw size={13} className={q.isFetching ? 'spin' : ''} /> Atualizar</button>
          </>
        }
      />

      {prod && (prod.remediationCount > 0 || prod.errorMessage) && (
        <div className={`alert ${prod.errorMessage ? 'alert-error' : 'alert-info'} mb-16`}>
          <AlertTriangle size={16} />
          <div>
            {prod.errorMessage ? <><strong>Última falha ({prod.failedStep}):</strong> {prod.errorMessage} </> : null}
            {prod.remediationCount > 0 && <>Correções automáticas de QC aplicadas: {prod.remediationCount}.</>}
          </div>
        </div>
      )}

      <SectionCard
        title={<><Clock size={15} className="text-green" /> Linha do tempo</>}
        subtitle={`Roteiro: ${fmtDuration(d.script.estimatedDurationSeconds)} estimados na narração · ${scenes.reduce((a, s) => a + (s.narrationExcerpt?.length || 0), 0)} caracteres nos trechos`}
        className="mb-16"
      >
        {scenes.length === 0 ? <div className="muted">Sem cenas.</div> : (
          <>
            <div className="flex" style={{ height: 34, borderRadius: 8, overflow: 'hidden', border: '1px solid var(--line-strong)', background: '#08110f' }}>
              {scenes.map((s, i) => (
                <div key={s.id} title={`Cena ${s.number} · ${fmtSeconds(s.durationSeconds)}`} style={{
                  width: `${(s.durationSeconds / Math.max(total, 0.1)) * 100}%`, minWidth: 4,
                  background: i % 2 === 0 ? 'linear-gradient(180deg, rgba(45,245,152,0.34), rgba(45,245,152,0.12))' : 'linear-gradient(180deg, rgba(92,184,255,0.28), rgba(92,184,255,0.1))',
                  borderRight: '1px solid rgba(5,9,8,0.65)', display: 'grid', placeItems: 'center', fontSize: 10.5, fontFamily: 'var(--mono)', color: 'var(--text)', overflow: 'hidden',
                }}>{String(s.number).padStart(2, '0')}</div>
              ))}
            </div>
            <div className="flex justify-between mt-8 code-line">
              <span>0.0s</span>
              <span>{fmtSeconds(total)}</span>
            </div>
          </>
        )}
      </SectionCard>

      {scenes.length === 0 ? (
        <div className="card"><EmptyState icon={<PanelsTopLeft size={30} />} title="Storyboard ainda não gerado">As cenas são criadas na etapa “Criando storyboard” do pipeline.</EmptyState></div>
      ) : (
        <div className="flex flex-col gap-16">
          {scenes.map((s) => (
            <SceneEditor
              key={s.id}
              scriptId={scriptId!}
              scene={s}
              allowedMovements={d.allowedMovements ?? []}
              allowedTransitions={d.allowedTransitions ?? []}
              onSaved={(res: any) => {
                toast.push('success', `Cena ${s.number} atualizada. Duração total: ${fmtDuration(res.totalDurationSeconds)}.`);
                invalidate();
              }}
            />
          ))}
        </div>
      )}

      {d.video && (
        <div className="card card-pad mt-16 flex items-center gap-12 wrap" style={{ padding: '12px 16px' }}>
          <Film size={16} className="text-green" />
          <span style={{ fontSize: 13 }}>Vídeo renderizado: <Link to="/videos"><strong>{d.video.code}</strong></Link> · QC {d.video.qualityStatus} · {fmtDuration(d.video.durationSeconds)} · criado em {fmtDateTime(d.video.createdAt)}</span>
          <span className="dim" style={{ fontSize: 12 }}>Edições no storyboard valem para novas versões/novas produções — o vídeo já renderizado não muda automaticamente.</span>
        </div>
      )}
    </>
  );
}

// ---------------------------------------------------------------------------------------
function SceneEditor({ scriptId, scene, allowedMovements, allowedTransitions, onSaved }: {
  scriptId: string; scene: Scene; allowedMovements: string[]; allowedTransitions: string[]; onSaved: (res: any) => void;
}) {
  const [excerpt, setExcerpt] = useState(scene.narrationExcerpt ?? '');
  const [visual, setVisual] = useState(scene.visualDescription ?? '');
  const [prompt, setPrompt] = useState(scene.imagePrompt ?? '');
  const [movement, setMovement] = useState(scene.cameraMovement || 'zoom-in');
  const [transition, setTransition] = useState(scene.transition || 'fade');
  const [duration, setDuration] = useState(String(scene.durationSeconds ?? 5));
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    setExcerpt(scene.narrationExcerpt ?? '');
    setVisual(scene.visualDescription ?? '');
    setPrompt(scene.imagePrompt ?? '');
    setMovement(scene.cameraMovement || 'zoom-in');
    setTransition(scene.transition || 'fade');
    setDuration(String(scene.durationSeconds ?? 5));
  }, [scene.id, scene.narrationExcerpt, scene.visualDescription, scene.imagePrompt, scene.cameraMovement, scene.transition, scene.durationSeconds]);

  const dirty = useMemo(() => (
    excerpt !== (scene.narrationExcerpt ?? '') || visual !== (scene.visualDescription ?? '') || prompt !== (scene.imagePrompt ?? '')
    || movement !== (scene.cameraMovement || 'zoom-in') || transition !== (scene.transition || 'fade') || Number(duration) !== scene.durationSeconds
  ), [scene, excerpt, visual, prompt, movement, transition, duration]);

  const save = async () => {
    const dur = Number(duration);
    if (!Number.isFinite(dur) || dur < 1 || dur > 40) return;
    setBusy(true);
    try {
      const res = await api(`/storyboards/${scriptId}/scenes/${scene.id}`, {
        method: 'PATCH',
        body: { narrationExcerpt: excerpt, visualDescription: visual, imagePrompt: prompt, cameraMovement: movement, transition, durationSeconds: dur },
      });
      onSaved(res);
    } catch (err) {
      // O erro é exibido pelo alerta global via toast? Mantemos feedback local mínimo.
      window.alert(errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  const movementOptions = allowedMovements.includes(movement) || !movement ? allowedMovements : [movement, ...allowedMovements];
  const transitionOptions = allowedTransitions.includes(transition) || !transition ? allowedTransitions : [transition, ...allowedTransitions];

  return (
    <div className="card scene-card">
      <div className="flex flex-col gap-8">
        {scene.image ? (
          <a href={apiUrl(scene.image.url)} target="_blank" rel="noreferrer" title="Abrir imagem em tamanho real">
            <img className="scene-thumb" src={apiUrl(scene.image.url)} alt={`Cena ${scene.number}`} loading="lazy" />
          </a>
        ) : (
          <div className="scene-thumb" style={{ display: 'grid', placeItems: 'center', color: 'var(--dim)' }}><ImageIcon size={24} /></div>
        )}
        <div className="flex items-center justify-between" style={{ fontSize: 11 }}>
          <Badge tone={scene.status === 'ImageReady' ? 'green' : scene.status === 'Failed' ? 'red' : 'gray'}>{scene.status === 'ImageReady' ? 'Imagem pronta' : scene.status === 'Failed' ? 'Falhou' : 'Sem imagem'}</Badge>
          {scene.image?.isDemo && <DemoBadge small />}
        </div>
        {scene.narration ? (
          <div>
            <div className="flex items-center gap-6 mb-4 dim" style={{ fontSize: 11 }}><Volume2 size={12} /> narração da cena</div>
            <audio controls preload="none" src={apiUrl(scene.narration.url)} style={{ width: '100%', height: 32 }} />
          </div>
        ) : <div className="dim" style={{ fontSize: 11.5 }}>Narração ainda não gerada.</div>}
        {scene.image && (
          <div className="cell-sub" style={{ marginTop: 0 }}>
            {scene.image.provider}{scene.image.width ? ` · ${scene.image.width}×${scene.image.height}` : ''}
            {scene.image.license ? ` · ${scene.image.license}` : ''}
          </div>
        )}
      </div>

      <div className="grow" style={{ minWidth: 0 }}>
        <div className="flex items-center justify-between gap-10 wrap mb-12">
          <div className="flex items-center gap-8 wrap">
            <span className="scene-num">CENA {String(scene.number).padStart(2, '0')}</span>
            <Badge tone="gray"><Clock size={11} /> {fmtSeconds(scene.startSeconds)} → {fmtSeconds(scene.endSeconds)}</Badge>
            <span className="dim mono" style={{ fontSize: 11 }}>atualizada {fmtRelative(scene.updatedAt)}</span>
          </div>
          <div className="flex gap-6">
            <button className="btn btn-sm btn-ghost" disabled={!dirty || busy} onClick={() => {
              setExcerpt(scene.narrationExcerpt ?? ''); setVisual(scene.visualDescription ?? ''); setPrompt(scene.imagePrompt ?? '');
              setMovement(scene.cameraMovement || 'zoom-in'); setTransition(scene.transition || 'fade'); setDuration(String(scene.durationSeconds ?? 5));
            }}><Undo2 size={13} /> Descartar</button>
            <button className="btn btn-sm btn-primary" disabled={!dirty || busy || !Number.isFinite(Number(duration)) || Number(duration) < 1 || Number(duration) > 40} onClick={save}>
              {busy ? <span className="spinner" /> : <Save size={13} />} Salvar cena
            </button>
          </div>
        </div>

        <div className="form-grid" style={{ gridTemplateColumns: 'minmax(0, 1fr) minmax(0, 1fr)', gap: 11 }}>
          <Field label="Trecho da narração" className="span-2" hint="Texto narrado nesta cena (mínimo 1 caractere, máximo 3.000).">
            <textarea className="textarea" rows={2} value={excerpt} onChange={(e) => setExcerpt(e.target.value)} maxLength={3000} style={{ minHeight: 62 }} />
          </Field>
          <Field label="Descrição visual" className="span-2" hint="O que aparece na tela (máximo 2.000 caracteres).">
            <textarea className="textarea" rows={2} value={visual} onChange={(e) => setVisual(e.target.value)} maxLength={2000} style={{ minHeight: 62 }} />
          </Field>
          <Field label="Prompt de imagem" className="span-2" hint="Instrução usada para gerar a imagem da cena (máximo 2.000 caracteres). Alterar aqui não regenera a imagem já existente.">
            <textarea className="textarea" rows={2} value={prompt} onChange={(e) => setPrompt(e.target.value)} maxLength={2000} style={{ minHeight: 62 }} />
          </Field>
          <Field label="Movimento de câmera">
            <select className="select" value={movement} onChange={(e) => setMovement(e.target.value)}>
              {movementOptions.map((m) => <option key={m} value={m}>{MOVE_LABEL[m] ?? m}</option>)}
            </select>
          </Field>
          <Field label="Transição">
            <select className="select" value={transition} onChange={(e) => setTransition(e.target.value)}>
              {transitionOptions.map((t) => <option key={t} value={t}>{TRANSITION_LABEL[t] ?? t}</option>)}
            </select>
          </Field>
          <Field label="Duração da cena (segundos)" hint="Entre 1 e 40 segundos. A linha do tempo (início/fim) é recalculada ao salvar.">
            <input className="input" type="number" min={1} max={40} step={0.1} value={duration} onChange={(e) => setDuration(e.target.value)} />
          </Field>
          <div className="flex items-end">
            <div className="muted" style={{ fontSize: 12 }}>
              {dirty ? <span className="text-amber">Alterações não salvas nesta cena.</span> : <span className="flex items-center gap-6"><Check size={13} className="text-green" /> Cena sincronizada com o servidor.</span>}
            </div>
          </div>
        </div>
        {scene.effectsJson && scene.effectsJson !== '{}' && scene.effectsJson !== '[]' && (
          <div className="code-line mt-8">efeitos: {scene.effectsJson}</div>
        )}
      </div>
    </div>
  );
}
