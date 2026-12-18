import { useEffect, useState, type FormEvent } from 'react';
import { useNavigate, useSearchParams } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, BookOpen, Check, CheckCircle2, Copy, ExternalLink, Link2, Pencil, Plus, RefreshCw, RotateCw, Settings2,
  Share2, ShieldAlert, Sparkles, Trash2, Unlink, Youtube, Instagram, Music2, X,
} from 'lucide-react';
import { api, errorMessage } from '../lib/api';
import { fmtDateTime, fmtRelative } from '../lib/format';
import {
  Badge, Card, CATEGORY_OPTIONS, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, Modal, PageHead, SectionCard, StatusBadge,
  Toggle, platformLabel, useToast,
} from '../components/ui';
import { CopyButton } from '../components/ui';

type Channel = {
  id: string; name: string; slug: string; description: string; language: string; categoryFocus: string; categories: string[];
  visualStylePrompt: string; targetDurationSeconds: number; minReliabilityScore: number; autoPublish: boolean; isActive: boolean;
  voiceProvider: string | null; voiceId: string | null; voiceSpeed: number; musicVolume: number; createdAt: string; updatedAt: string;
  stats: { productions: number; published: number; videos: number; accounts: number; connectedAccounts: number; schedules: number; activeSchedules: number };
};
type Account = {
  id: string; channelId: string; channelName: string | null; platform: string; platformLabel: string; displayName: string;
  externalAccountId: string | null; status: string; statusLabel: string; tokenExpiresAt: string | null; scopes: string | null;
  hasAccessToken: boolean; hasRefreshToken: boolean; connectedAt: string | null; updatedAt: string;
  publicationsTotal: number; publicationsPublished: number;
};
type PublisherStatus = { platform: string; platformLabel: string; configured: boolean; missingConfiguration: string[]; redirectUri: string };
type PublisherIntegration = { platform: string; name: string; configured: boolean; missingConfiguration: string[]; redirectUri: string; approvalNote: string };

const PLATFORMS: { key: string; label: string; icon: typeof Youtube }[] = [
  { key: 'YouTubeShorts', label: 'YouTube Shorts', icon: Youtube },
  { key: 'InstagramReels', label: 'Instagram Reels', icon: Instagram },
  { key: 'TikTok', label: 'TikTok', icon: Music2 },
];

const ACCOUNT_STATUS_TONE: Record<string, 'green' | 'amber' | 'red' | 'gray'> = { Connected: 'green', NeedsReauth: 'amber', Error: 'red', Disconnected: 'gray' };

export default function Canais() {
  const qc = useQueryClient();
  const toast = useToast();
  const navigate = useNavigate();
  const [searchParams] = useSearchParams();
  const [editChannel, setEditChannel] = useState<Channel | 'new' | null>(null);
  const [connect, setConnect] = useState<{ channelId: string; platform: string } | null>(null);

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels') });
  const accounts = useQuery({ queryKey: ['accounts'], queryFn: () => api<{ items: Account[] }>('/accounts') });
  const pubStatus = useQuery({ queryKey: ['accounts-status'], queryFn: () => api<{ publishers: PublisherStatus[]; demoMode: any }>('/accounts/status') });
  const integrations = useQuery({
    queryKey: ['settings-integrations'],
    queryFn: () => api<any>('/settings/integrations'),
    select: (raw: any): PublisherIntegration[] => {
      const list = raw?.publishers ?? raw?.Publishers ?? [];
      return list.map((p: any) => ({
        platform: p.platform ?? p.Platform, name: p.name ?? p.Name, configured: p.configured ?? p.Configured,
        missingConfiguration: p.missingConfiguration ?? p.MissingConfiguration ?? [],
        redirectUri: p.redirectUri ?? p.RedirectUri ?? '', approvalNote: p.approvalNote ?? p.ApprovalNote ?? '',
      }));
    },
  });

  const refreshAll = () => {
    qc.invalidateQueries({ queryKey: ['channels'] });
    qc.invalidateQueries({ queryKey: ['accounts'] });
    qc.invalidateQueries({ queryKey: ['accounts-status'] });
    qc.invalidateQueries({ queryKey: ['settings-integrations'] });
    qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
  };

  // Retorno do OAuth oficial: a API redireciona para /canais?oauth=success|error&platform=...&message=...
  useEffect(() => {
    const result = searchParams.get('oauth');
    if (!result) return;
    if (result === 'success') {
      toast.push('success', `Conta ${platformLabel(searchParams.get('platform'))} conectada com sucesso via OAuth oficial.`);
      refreshAll();
    } else {
      toast.push('error', searchParams.get('message') || 'Falha ao conectar a conta.');
    }
    navigate('/canais', { replace: true });
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [searchParams.toString()]);

  const publisherByPlatform = (platform: string): PublisherStatus | undefined => (pubStatus.data?.publishers ?? []).find((p) => p.platform === platform);
  const integrationByPlatform = (platform: string): PublisherIntegration | undefined => (integrations.data ?? []).find((p) => p.platform === platform);

  const accountAction = async (key: string, fn: () => Promise<any>) => {
    setConnect((prev) => prev); // no-op
    try {
      const res = await fn();
      toast.push('success', res?.message || 'Operação concluída.');
      refreshAll();
    } catch (err) {
      toast.push('error', errorMessage(err));
    }
  };

  const removeChannel = async (c: Channel) => {
    if (!window.confirm(`Excluir o canal "${c.name}"? Canais com produções ou vídeos não podem ser excluídos — nesse caso, desative-o.`)) return;
    try {
      const res = await api<{ message: string }>(`/channels/${c.id}`, { method: 'DELETE' });
      toast.push('success', res.message);
      refreshAll();
    } catch (err) {
      toast.push('error', errorMessage(err));
    }
  };

  const chanList = channels.data?.items ?? [];
  const accList = accounts.data?.items ?? [];
  const connectedCount = accList.filter((a) => a.status === 'Connected').length;

  return (
    <>
      <PageHead
        title="Canais e redes sociais"
        desc="Canais editoriais com identidade visual, voz, duração-alvo e limites de confiabilidade — além das contas oficiais conectadas via OAuth para publicar no YouTube Shorts, Instagram Reels e TikTok."
        actions={
          <>
            <button className="btn" onClick={() => { channels.refetch(); accounts.refetch(); pubStatus.refetch(); }} disabled={channels.isFetching}><RefreshCw size={14} className={channels.isFetching ? 'spin' : ''} /> Atualizar</button>
            <button className="btn btn-primary" onClick={() => setEditChannel('new')}><Plus size={14} /> Novo canal</button>
          </>
        }
      />

      <SectionCard
        title={<><Share2 size={15} className="text-green" /> Plataformas de publicação</>}
        subtitle="Conexões oficiais (sem scraping). Configure as credenciais no ambiente e conecte cada conta pelo fluxo OAuth da plataforma."
        className="mb-16"
      >
        <div className="grid grid-3" style={{ gap: 12 }}>
          {PLATFORMS.map((pl) => {
            const Icon = pl.icon;
            const st = publisherByPlatform(pl.key);
            const integ = integrationByPlatform(pl.key);
            const configured = st?.configured ?? integ?.configured ?? false;
            const missing = st?.missingConfiguration ?? integ?.missingConfiguration ?? [];
            const redirectUri = st?.redirectUri ?? integ?.redirectUri ?? '';
            return (
              <div key={pl.key} className="reco" style={{ gap: 9 }}>
                <div className="flex items-center gap-10">
                  <div className="agent-symbol" style={{ width: 34, height: 34 }}><Icon size={17} /></div>
                  <div className="grow">
                    <div style={{ fontWeight: 700, fontSize: 13.5 }}>{pl.label}</div>
                    <div className="cell-sub" style={{ marginTop: 1 }}>{configured ? 'Credenciais configuradas' : 'Credenciais ausentes no ambiente'}</div>
                  </div>
                  <Badge tone={configured ? 'green' : 'amber'}>{configured ? 'pronto' : 'não configurado'}</Badge>
                </div>
                {!configured && missing.length > 0 && (
                  <div>
                    <div className="field-label mb-4">Variáveis ausentes</div>
                    <div className="flex gap-4 wrap">{missing.map((m) => <span className="chip mono" key={m}>{m}</span>)}</div>
                  </div>
                )}
                {redirectUri && (
                  <div>
                    <div className="field-label mb-4">URI de redirecionamento</div>
                    <div className="flex items-center gap-6">
                      <span className="code-line grow truncate" title={redirectUri}>{redirectUri}</span>
                      <CopyButton text={redirectUri} label="Copiar" />
                    </div>
                  </div>
                )}
                {integ?.approvalNote && (
                  <div className="alert alert-info" style={{ fontSize: 11.5, padding: '7px 9px' }}>
                    <ShieldAlert size={13} />
                    <div>{integ.approvalNote}</div>
                  </div>
                )}
              </div>
            );
          })}
        </div>
        <div className="alert alert-warn mt-12" style={{ fontSize: 12.5 }}>
          <Sparkles size={15} />
          <div>
            <strong>Modo demonstração:</strong> {pubStatus.data?.demoMode?.description ?? 'Publicações [DEMO] são simuladas em URLs demo.nexus.local, sem chamadas externas e sem custo.'}
          </div>
        </div>
      </SectionCard>

      <div className="flex items-center justify-between gap-12 mb-12 wrap">
        <div className="flex gap-16 wrap" style={{ fontSize: 13 }}>
          <span><strong>{chanList.length}</strong> <span className="muted">canal(is)</span></span>
          <span><strong>{chanList.filter((c) => c.isActive).length}</strong> <span className="muted">ativo(s)</span></span>
          <span><strong>{accList.length}</strong> <span className="muted">conta(s) cadastrada(s)</span></span>
          <span><strong className="text-green">{connectedCount}</strong> <span className="muted">conectada(s)</span></span>
        </div>
      </div>

      {channels.isLoading ? <LoadingBlock label="Carregando canais…" /> : channels.isError ? <ErrorAlert error={channels.error} onRetry={() => channels.refetch()} /> : chanList.length === 0 ? (
        <div className="card"><EmptyState icon={<Share2 size={30} />} title="Nenhum canal cadastrado">Crie um canal em “Novo canal” para começar a produzir.</EmptyState></div>
      ) : (
        <div className="flex flex-col gap-18" style={{ gap: 18 }}>
          {chanList.map((c) => {
            const mine = accList.filter((a) => a.channelId === c.id);
            return (
              <Card key={c.id}>
                <div className="card-head">
                  <div className="flex items-start gap-12">
                    <div className="brand-mark" style={{ width: 40, height: 40 }}><Sparkles size={18} /></div>
                    <div>
                      <div className="flex items-center gap-8 wrap">
                        <span style={{ fontWeight: 800, fontSize: 16 }}>{c.name}</span>
                        {c.isActive ? <Badge tone="green">ativo</Badge> : <Badge tone="gray">inativo</Badge>}
                        {c.autoPublish && <Badge tone="blue">auto-publicação</Badge>}
                        <span className="chip mono">/{c.slug}</span>
                      </div>
                      <div className="card-sub" style={{ maxWidth: 720 }}>{c.description || 'Sem descrição.'}</div>
                    </div>
                  </div>
                  <div className="flex gap-6 wrap">
                    <button className="btn btn-sm" onClick={() => setEditChannel(c)}><Pencil size={13} /> Editar</button>
                    <button className="btn btn-sm btn-danger" onClick={() => removeChannel(c)} title="Só é possível excluir canais sem produções ou vídeos"><Trash2 size={13} /> Excluir</button>
                  </div>
                </div>
                <div className="card-body">
                  <div className="grid grid-4 mb-12" style={{ gap: 8 }}>
                    <div className="reco" style={{ padding: '9px 11px' }}><div className="stat-label">Produções</div><div style={{ fontWeight: 800, fontSize: 17 }}>{c.stats.productions} <span className="muted" style={{ fontSize: 11.5, fontWeight: 500 }}>({c.stats.published} publicadas)</span></div></div>
                    <div className="reco" style={{ padding: '9px 11px' }}><div className="stat-label">Vídeos</div><div style={{ fontWeight: 800, fontSize: 17 }}>{c.stats.videos}</div></div>
                    <div className="reco" style={{ padding: '9px 11px' }}><div className="stat-label">Agendas</div><div style={{ fontWeight: 800, fontSize: 17 }}>{c.stats.schedules} <span className="muted" style={{ fontSize: 11.5, fontWeight: 500 }}>({c.stats.activeSchedules} ativas)</span></div></div>
                    <div className="reco" style={{ padding: '9px 11px' }}><div className="stat-label">Contas conectadas</div><div style={{ fontWeight: 800, fontSize: 17 }} className={c.stats.connectedAccounts > 0 ? 'text-green' : ''}>{c.stats.connectedAccounts}/{c.stats.accounts}</div></div>
                  </div>

                  <div className="flex gap-6 wrap mb-12">
                    <Badge tone="gray"><BookOpen size={11} /> {c.categories.map((cat) => CATEGORY_OPTIONS.find((o) => o.value === cat)?.label ?? cat).join(' · ')}</Badge>
                    <Badge tone="gray">idioma {c.language}</Badge>
                    <Badge tone="gray">alvo {c.targetDurationSeconds}s</Badge>
                    <Badge tone="gray">confiabilidade mín. {c.minReliabilityScore}/100</Badge>
                    <Badge tone="gray">voz {c.voiceProvider || 'auto'}{c.voiceId ? ` · ${c.voiceId}` : ''} · vel. {c.voiceSpeed}</Badge>
                    <Badge tone="gray">música {Math.round((c.musicVolume ?? 0) * 100)}%</Badge>
                  </div>

                  {c.visualStylePrompt && (
                    <div className="mb-12">
                      <div className="field-label mb-4">Estilo visual</div>
                      <div className="muted" style={{ fontSize: 12.5 }}>{c.visualStylePrompt}</div>
                    </div>
                  )}

                  <div className="divider" style={{ margin: '10px 0 14px' }} />
                  <div className="field-label mb-8 flex items-center gap-6"><Link2 size={13} /> Contas conectadas a este canal</div>
                  <div className="grid grid-3" style={{ gap: 10 }}>
                    {PLATFORMS.map((pl) => {
                      const Icon = pl.icon;
                      const acc = mine.find((a) => a.platform === pl.key);
                      const st = publisherByPlatform(pl.key);
                      const integ = integrationByPlatform(pl.key);
                      const configured = st?.configured ?? integ?.configured ?? false;
                      const missing = st?.missingConfiguration ?? integ?.missingConfiguration ?? [];
                      return (
                        <div key={pl.key} className="reco" style={{ gap: 8 }}>
                          <div className="flex items-center gap-8">
                            <Icon size={15} className="text-green" />
                            <span style={{ fontWeight: 700, fontSize: 13 }}>{pl.label}</span>
                            <div className="grow" />
                            {acc ? <StatusBadge status={acc.status} label={acc.statusLabel} tone={ACCOUNT_STATUS_TONE[acc.status]} /> : <Badge tone="gray">sem conta</Badge>}
                          </div>
                          {acc ? (
                            <>
                              <div style={{ fontSize: 12.5, fontWeight: 600 }}>{acc.displayName}</div>
                              <div className="cell-sub" style={{ marginTop: 0 }}>
                                {acc.externalAccountId ? `ID ${acc.externalAccountId} · ` : ''}
                                {acc.hasAccessToken ? 'token armazenado (criptografado)' : 'sem token'} · {acc.publicationsPublished}/{acc.publicationsTotal} publicações
                              </div>
                              {acc.tokenExpiresAt && <div className="cell-sub" style={{ marginTop: 0 }}>token expira {fmtDateTime(acc.tokenExpiresAt)}</div>}
                              <div className="flex gap-6 wrap mt-4">
                                {configured && (
                                  <button className="btn btn-sm btn-primary" disabled={!configured} onClick={() => setConnect({ channelId: c.id, platform: pl.key })}>
                                    <RotateCw size={12} /> Reconectar (OAuth)
                                  </button>
                                )}
                                {acc.hasRefreshToken && (
                                  <button className="btn btn-sm" onClick={() => accountAction('refresh', () => api(`/accounts/${acc.id}/refresh`, { method: 'POST' }))} title="Renovar token usando o refresh token">
                                    <RefreshCw size={12} /> Renovar token
                                  </button>
                                )}
                                {acc.hasAccessToken && (
                                  <button className="btn btn-sm btn-amber" onClick={() => { if (window.confirm('Desconectar esta conta e remover os tokens armazenados?')) accountAction('disc', () => api(`/accounts/${acc.id}/disconnect`, { method: 'POST' })); }} title="Remove os tokens; histórico de publicações é mantido">
                                    <Unlink size={12} /> Desconectar
                                  </button>
                                )}
                                {acc.publicationsTotal === 0 && (
                                  <button className="btn btn-sm btn-danger btn-icon" title="Excluir conta (sem histórico de publicações)" onClick={() => { if (window.confirm('Excluir esta conta?')) accountAction('del', () => api(`/accounts/${acc.id}`, { method: 'DELETE' })); }}><Trash2 size={12} /></button>
                                )}
                              </div>
                            </>
                          ) : (
                            <>
                              <div className="cell-sub" style={{ marginTop: 0 }}>Nenhuma conta conectada para esta plataforma.</div>
                              {configured ? (
                                <button className="btn btn-sm btn-primary" onClick={() => setConnect({ channelId: c.id, platform: pl.key })}><Link2 size={12} /> Conectar via OAuth</button>
                              ) : (
                                <div>
                                  <button className="btn btn-sm" disabled title="Configure as credenciais no ambiente antes de conectar"><Settings2 size={12} /> Integração não configurada</button>
                                  {missing.length > 0 && <div className="flex gap-4 wrap mt-8">{missing.map((m) => <span className="chip mono" key={m}>{m}</span>)}</div>}
                                </div>
                              )}
                            </>
                          )}
                        </div>
                      );
                    })}
                  </div>
                </div>
              </Card>
            );
          })}
        </div>
      )}

      <OAuthModal
        request={connect}
        onClose={() => setConnect(null)}
        onDone={() => { refreshAll(); }}
      />
      <ChannelModal channel={editChannel} onClose={() => setEditChannel(null)} />
    </>
  );
}

// ---------------------------------------------------------------------------------------
function OAuthModal({ request, onClose, onDone }: { request: { channelId: string; platform: string } | null; onClose: () => void; onDone: () => void }) {
  const toast = useToast();
  const [url, setUrl] = useState('');
  const [state, setState] = useState('');
  const [redirectUri, setRedirectUri] = useState('');
  const [expires, setExpires] = useState(600);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string | null>(null);

  useEffect(() => {
    if (!request) return;
    setBusy(true); setError(null); setUrl(''); setState(''); setRedirectUri('');
    api<{ authorizationUrl: string; state: string; redirectUri: string; expiresInSeconds: number }>(`/accounts/platforms/${request.platform}/authorize`, {
      method: 'POST', body: { channelId: request.channelId },
    }).then((res) => { setUrl(res.authorizationUrl); setState(res.state); setRedirectUri(res.redirectUri); setExpires(res.expiresInSeconds); })
      .catch((err) => setError(errorMessage(err)))
      .finally(() => setBusy(false));
  }, [request?.channelId, request?.platform]);

  if (!request) return null;
  const close = () => { setUrl(''); onClose(); onDone(); };

  return (
    <Modal
      open={!!request}
      onClose={close}
      title={<span className="flex items-center gap-8"><Link2 size={16} className="text-green" /> Conectar {platformLabel(request.platform)} via OAuth oficial</span>}
      footer={
        <>
          <button className="btn" onClick={close}>Fechar</button>
          {url && <a className="btn btn-primary" href={url} target="_blank" rel="noreferrer" onClick={() => { window.setTimeout(onDone, 1200); }}><ExternalLink size={14} /> Abrir página de autorização</a>}
        </>
      }
    >
      {busy ? <LoadingBlock label="Preparando fluxo OAuth…" /> : error ? <ErrorAlert error={error} /> : (
        <>
          <div className="alert alert-info mb-12">
            <ShieldAlert size={16} />
            <div>
              O NEXUS redirecionará você para a página oficial da plataforma. Após autorizar, a plataforma retorna para o NEXUS, que troca o código por tokens e os armazena <strong>criptografados</strong> no banco (AES-256-GCM). Nenhuma senha é solicitada ou armazenada.
            </div>
          </div>
          <dl className="kv">
            <dt>Plataforma</dt><dd>{platformLabel(request.platform)}</dd>
            <dt>Canal</dt><dd className="mono" style={{ fontSize: 11.5 }}>{request.channelId}</dd>
            <dt>URI de redirecionamento</dt><dd><span className="code-line" style={{ wordBreak: 'break-all' }}>{redirectUri}</span> <CopyButton text={redirectUri} /></dd>
            <dt>Validade</dt><dd>{Math.round(expires / 60)} minutos · estado de uso único (anti-CSRF)</dd>
            <dt>Estado OAuth</dt><dd className="mono" style={{ fontSize: 10.5, wordBreak: 'break-all' }}>{state}</dd>
          </dl>
          <div className="alert alert-warn mt-12" style={{ fontSize: 12.5 }}>
            <AlertTriangle size={15} />
            <div>
              Se a página abrir em outra aba, conclua a autorização nela e volte para esta aba — a conta aparecerá automaticamente na lista de <strong>Canais e redes sociais</strong> (a lista é atualizada ao fechar este diálogo). Se a plataforma exigir aprovação do aplicativo (Google/Meta/TikTok), contas de teste precisam estar cadastradas no app.
            </div>
          </div>
        </>
      )}
    </Modal>
  );
}

// ---------------------------------------------------------------------------------------
function ChannelModal({ channel, onClose }: { channel: Channel | 'new' | null; onClose: () => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const isNew = channel === 'new';
  const existing = channel && channel !== 'new' ? channel : null;

  const [name, setName] = useState('');
  const [slug, setSlug] = useState('');
  const [description, setDescription] = useState('');
  const [language, setLanguage] = useState('pt-BR');
  const [cats, setCats] = useState<string[]>(CATEGORY_OPTIONS.map((c) => c.value));
  const [visualStyle, setVisualStyle] = useState('');
  const [targetDuration, setTargetDuration] = useState('45');
  const [minReliability, setMinReliability] = useState('55');
  const [autoPublish, setAutoPublish] = useState(false);
  const [isActive, setIsActive] = useState(true);
  const [voiceProvider, setVoiceProvider] = useState('');
  const [voiceId, setVoiceId] = useState('');
  const [voiceSpeed, setVoiceSpeed] = useState('1');
  const [musicVolume, setMusicVolume] = useState('0.12');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!channel) return;
    if (channel === 'new') {
      setName(''); setSlug(''); setDescription(''); setLanguage('pt-BR'); setCats(CATEGORY_OPTIONS.map((c) => c.value)); setVisualStyle('');
      setTargetDuration('45'); setMinReliability('55'); setAutoPublish(false); setIsActive(true); setVoiceProvider(''); setVoiceId(''); setVoiceSpeed('1'); setMusicVolume('0.12');
    } else {
      setName(channel.name); setSlug(channel.slug); setDescription(channel.description ?? ''); setLanguage(channel.language ?? 'pt-BR');
      setCats(channel.categories?.length ? channel.categories : CATEGORY_OPTIONS.map((c) => c.value));
      setVisualStyle(channel.visualStylePrompt ?? ''); setTargetDuration(String(channel.targetDurationSeconds)); setMinReliability(String(channel.minReliabilityScore));
      setAutoPublish(channel.autoPublish); setIsActive(channel.isActive); setVoiceProvider(channel.voiceProvider ?? ''); setVoiceId(channel.voiceId ?? '');
      setVoiceSpeed(String(channel.voiceSpeed)); setMusicVolume(String(channel.musicVolume));
    }
  }, [channel]);

  const toggleCat = (value: string) => setCats((prev) => prev.includes(value) ? prev.filter((c) => c !== value) : [...prev, value]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (name.trim().length < 2) { toast.push('error', 'Informe o nome do canal.'); return; }
    if (cats.length === 0) { toast.push('error', 'Selecione ao menos uma categoria.'); return; }
    const body: any = {
      name: name.trim(),
      description: description.trim(),
      language: language.trim() || 'pt-BR',
      categoryFocus: cats.join(','),
      visualStylePrompt: visualStyle.trim(),
      targetDurationSeconds: Number(targetDuration),
      minReliabilityScore: Number(minReliability),
      autoPublish,
      isActive,
      voiceProvider: voiceProvider.trim() || null,
      voiceId: voiceId.trim() || null,
      voiceSpeed: Number(voiceSpeed),
      musicVolume: Number(musicVolume),
    };
    if (isNew) body.slug = slug.trim() || null;
    else if (slug.trim() && slug.trim() !== existing!.slug) body.slug = slug.trim();
    if (isNew && !body.visualStylePrompt) delete body.visualStylePrompt;
    setBusy(true);
    try {
      if (isNew) await api('/channels', { method: 'POST', body });
      else await api(`/channels/${existing!.id}`, { method: 'PUT', body });
      toast.push('success', isNew ? 'Canal criado.' : 'Canal atualizado.');
      qc.invalidateQueries({ queryKey: ['channels'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      onClose();
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={!!channel}
      onClose={onClose}
      size="wide"
      title={isNew ? <span className="flex items-center gap-8"><Plus size={16} className="text-green" /> Novo canal</span> : <span className="flex items-center gap-8"><Pencil size={15} className="text-green" /> Editar canal · {existing?.name}</span>}
      footer={
        <>
          <button className="btn" type="button" onClick={onClose}>Cancelar</button>
          <button className="btn btn-primary" type="submit" form="channel-form" disabled={busy}>{busy ? <span className="spinner" /> : <Check size={14} />} {isNew ? 'Criar canal' : 'Salvar alterações'}</button>
        </>
      }
    >
      <form id="channel-form" onSubmit={submit}>
        <div className="form-grid" style={{ gridTemplateColumns: 'repeat(3, minmax(0, 1fr))' }}>
          <Field label="Nome *" className="span-2">
            <input className="input" value={name} onChange={(e) => setName(e.target.value)} maxLength={120} required autoFocus />
          </Field>
          <Field label="Identificador (slug)" hint={isNew ? 'Opcional: gerado a partir do nome.' : 'Alterar o slug pode afetar integrações externas.'}>
            <input className="input mono" value={slug} onChange={(e) => setSlug(e.target.value)} maxLength={70} placeholder={isNew ? 'auto' : undefined} />
          </Field>
          <Field label="Descrição" className="span-2">
            <textarea className="textarea" rows={2} value={description} onChange={(e) => setDescription(e.target.value)} maxLength={1500} style={{ minHeight: 62 }} />
          </Field>
          <Field label="Idioma">
            <input className="input" value={language} onChange={(e) => setLanguage(e.target.value)} maxLength={12} placeholder="pt-BR" />
          </Field>
          <Field label="Categorias editoriais *" className="span-2" hint="O canal só recebe pautas destas categorias.">
            <div className="flex gap-6 wrap" style={{ paddingTop: 4 }}>
              {CATEGORY_OPTIONS.map((c) => (
                <label key={c.value} className={`chip ${cats.includes(c.value) ? 'active' : ''}`} style={{ cursor: 'pointer', borderColor: cats.includes(c.value) ? 'var(--green-line)' : undefined, color: cats.includes(c.value) ? 'var(--green)' : undefined, padding: '5px 9px' }}>
                  <input type="checkbox" checked={cats.includes(c.value)} onChange={() => toggleCat(c.value)} style={{ accentColor: 'var(--green)', margin: 0 }} /> {c.label}
                </label>
              ))}
            </div>
          </Field>
          <Field label="Duração alvo (10–180 s)">
            <input className="input" type="number" min={10} max={180} step={1} value={targetDuration} onChange={(e) => setTargetDuration(e.target.value)} />
          </Field>
          <Field label="Estilo visual padrão" className="span-2" hint="Usado nos prompts de imagem (obrigatório em canais reais; máximo 1.500 caracteres).">
            <textarea className="textarea" rows={2} value={visualStyle} onChange={(e) => setVisualStyle(e.target.value)} maxLength={1500} style={{ minHeight: 62 }} placeholder="Ex.: iluminação cinematográfica, tons escuros, textura de filme, sem texto na imagem" />
          </Field>
          <Field label="Confiabilidade mínima da pesquisa (0–100)" hint="Nota mínima para aprovar automaticamente a pauta.">
            <input className="input" type="number" min={0} max={100} step={1} value={minReliability} onChange={(e) => setMinReliability(e.target.value)} />
          </Field>
          <Field label="Provedor de voz" hint="Opcional. 'auto' segue o ambiente.">
            <input className="input" value={voiceProvider} onChange={(e) => setVoiceProvider(e.target.value)} maxLength={40} placeholder="auto" />
          </Field>
          <Field label="ID da voz" hint="Opcional. Ex.: voz específica do provedor.">
            <input className="input" value={voiceId} onChange={(e) => setVoiceId(e.target.value)} maxLength={120} placeholder="padrão do provedor" />
          </Field>
          <Field label="Velocidade da voz (0.7–1.3)">
            <input className="input" type="number" min={0.7} max={1.3} step={0.05} value={voiceSpeed} onChange={(e) => setVoiceSpeed(e.target.value)} />
          </Field>
          <Field label="Volume da trilha (0–1)" hint="0 = sem trilha.">
            <input className="input" type="number" min={0} max={1} step={0.02} value={musicVolume} onChange={(e) => setMusicVolume(e.target.value)} />
          </Field>
          <div className="flex flex-col gap-8" style={{ paddingTop: 20 }}>
            <Toggle checked={isActive} onChange={setIsActive} label={isActive ? 'Canal ativo' : 'Canal inativo'} />
            <Toggle checked={autoPublish} onChange={setAutoPublish} label={autoPublish ? 'Publicar automaticamente após QC' : 'Publicação manual'} />
          </div>
        </div>
        {autoPublish && (
          <div className="alert alert-info mt-12" style={{ fontSize: 12 }}>
            <ShieldAlert size={14} />
            <div>Com auto-publicação, cada produção aprovada no QC (status “Pronto para publicar”) cria publicações para as plataformas com contas <strong>conectadas</strong>. Sem contas conectadas (ou em produções [DEMO], que usam URLs simuladas), nada é enviado de verdade. Conteúdo reprovado no QC nunca é publicado.</div>
          </div>
        )}
      </form>
    </Modal>
  );
}
