import { useEffect, useMemo, useState, type FormEvent, type ReactNode } from 'react';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, Ban, Check, CheckCircle2, CircleAlert, Database, KeyRound, Plug, RefreshCw, Save, Server, Settings2,
  ShieldAlert, ShieldCheck, Terminal, Undo2, XCircle,
} from 'lucide-react';
import { api, errorMessage } from '../lib/api';
import { fmtDateTime, fmtRelative } from '../lib/format';
import { useAuth } from '../lib/auth';
import {
  Badge, ErrorAlert, Field, LoadingBlock, PageHead, SectionCard, Tabs, Toggle, useToast, type Tone,
} from '../components/ui';
import { CopyButton } from '../components/ui';

type SettingItem = { key: string; group: string; label: string; type: string; description: string; min: number | null; max: number | null; step: number | null; unit: string | null; value: string };
type PauseInfo = { paused: boolean; pauseIsAuto?: boolean; pauseReason: string | null; blockReason: string | null; consecutiveFailures?: number; autoPauseErrorThreshold?: number; canStartRealProduction?: boolean };
type SettingsResponse = { items: SettingItem[]; groups: string[]; pause: PauseInfo; lastUpdatedAt: string | null };
type Provider = { kind: string; name: string; isConfigured: boolean; missingConfiguration: string[]; isDemo: boolean };
type IntegrationGroup = { key: string; name: string; description: string; selected: string; providers: Provider[]; missingAny: string[]; note: string | null };
type Publisher = { platform: string; name: string; configured: boolean; missingConfiguration: string[]; redirectUri: string; approvalNote: string };
type IntegrationItem = { key: string; name: string; category: string; isConfigured: boolean; detail: string | null };
type ConfigStatus = {
  databaseConfigured: boolean; databaseDescription: string; ffmpegAvailable: boolean; ffmpegVersion: string;
  workersEnabled: boolean; autoMigrate: boolean; demoModeSetting: boolean;
  groups: IntegrationGroup[]; publishers: Publisher[]; integrations: IntegrationItem[];
};

const INTEGRATION_CATEGORY: Record<string, string> = {
  database: 'Banco de dados', ffmpeg: 'Mídia', workers: 'Processamento', migrations: 'Banco de dados',
  job: 'Processamento', demo: 'Demonstração', llm: 'IA', tts: 'IA', image: 'IA', search: 'IA', publishing: 'Publicação',
};

function boolOf(v: string) { return String(v).toLowerCase() === 'true' || v === '1'; }

export default function Configuracoes() {
  const [tab, setTab] = useState<'settings' | 'integrations' | 'security'>('settings');

  return (
    <>
      <PageHead
        title="Configurações"
        desc="Limites de orçamento, produção, qualidade, pausa automática, integrações externas e segurança da conta administrativa."
      />
      <div className="card">
        <div style={{ padding: '8px 16px 0' }}>
          <Tabs
            active={tab}
            onChange={(t) => setTab(t as 'settings' | 'integrations' | 'security')}
            tabs={[
              { id: 'settings', label: <><Settings2 size={14} /> Parâmetros</> },
              { id: 'integrations', label: <><Plug size={14} /> Integrações e ambiente</> },
              { id: 'security', label: <><KeyRound size={14} /> Segurança e senha</> },
            ]}
          />
        </div>
        {tab === 'settings' && <SettingsTab />}
        {tab === 'integrations' && <IntegrationsTab />}
        {tab === 'security' && <SecurityTab />}
      </div>
    </>
  );
}

// ---------------------------------------------------------------------------------------
function SettingsTab() {
  const qc = useQueryClient();
  const toast = useToast();
  const q = useQuery({ queryKey: ['settings'], queryFn: () => api<SettingsResponse>('/settings') });
  const [draft, setDraft] = useState<Record<string, string>>({});
  const [saving, setSaving] = useState(false);
  const [pauseModal, setPauseModal] = useState(false);

  useEffect(() => {
    if (q.data) {
      const d: Record<string, string> = {};
      for (const it of q.data.items) d[it.key] = it.value;
      setDraft(d);
    }
  }, [q.data?.lastUpdatedAt, q.data?.items.length]);

  const items = q.data?.items ?? [];
  const groups = q.data?.groups ?? [];
  const original = useMemo(() => Object.fromEntries(items.map((i) => [i.key, i.value])), [items]);
  const dirtyKeys = items.filter((i) => (draft[i.key] ?? '') !== (original[i.key] ?? '')).map((i) => i.key);

  const setValue = (key: string, value: string) => setDraft((d) => ({ ...d, [key]: value }));

  const save = async () => {
    if (dirtyKeys.length === 0) return;
    // Validação local básica de faixas
    for (const it of items) {
      if (!dirtyKeys.includes(it.key)) continue;
      const v = draft[it.key] ?? '';
      if (it.type === 'int' || it.type === 'decimal') {
        const n = Number(v.replace(',', '.'));
        if (v.trim() === '' || !Number.isFinite(n)) { toast.push('error', `“${it.label}”: informe um número válido.`); return; }
        if (it.min !== null && n < it.min) { toast.push('error', `“${it.label}”: valor mínimo ${it.min}.`); return; }
        if (it.max !== null && n > it.max) { toast.push('error', `“${it.label}”: valor máximo ${it.max}.`); return; }
      }
    }
    setSaving(true);
    try {
      const res = await api<any>('/settings', { method: 'PUT', body: { settings: dirtyKeys.map((key) => ({ key, value: String(draft[key] ?? '') })) } });
      toast.push('success', res.message || 'Configurações salvas.');
      if (res.pause?.blockReason && !res.pause?.canStartRealProduction) toast.push('info', `Ainda há bloqueio para produções reais: ${res.pause.blockReason}`);
      qc.invalidateQueries({ queryKey: ['settings'] });
      qc.invalidateQueries({ queryKey: ['finance-summary'] });
      qc.invalidateQueries({ queryKey: ['settings-integrations'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
      qc.invalidateQueries({ queryKey: ['channels'] });
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setSaving(false);
    }
  };

  const pauseAction = async (action: 'pause' | 'resume', reason?: string) => {
    setSaving(true);
    try {
      const res = action === 'pause'
        ? await api<any>('/settings/pause', { method: 'POST', body: { reason: reason?.trim() || undefined } })
        : await api<any>('/settings/resume', { method: 'POST' });
      toast.push(res.canStartRealProduction === false ? 'info' : 'success', res.message || 'Estado atualizado.');
      setPauseModal(false);
      qc.invalidateQueries({ queryKey: ['settings'] });
      qc.invalidateQueries({ queryKey: ['finance-summary'] });
      qc.invalidateQueries({ queryKey: ['dashboard-summary'] });
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setSaving(false);
    }
  };

  if (q.isLoading) return <div className="card-body"><LoadingBlock label="Carregando configurações…" /></div>;
  if (q.isError) return <div className="card-body"><ErrorAlert error={q.error} onRetry={() => q.refetch()} /></div>;
  if (!q.data) return null;
  const p = q.data.pause;

  return (
    <>
      <div className="card-body">
        <div className={`reco mb-16`} style={{ borderColor: p.paused ? 'rgba(255,102,117,0.4)' : 'var(--line)' }}>
          <div className="flex items-center gap-10 wrap">
            {p.paused ? <Ban size={18} className="text-red" /> : <ShieldCheck size={18} className="text-green" />}
            <div className="grow">
              <div className="flex items-center gap-8 wrap">
                <strong style={{ fontSize: 14 }}>Automação {p.paused ? 'pausada' : 'ativa'}</strong>
                {p.paused && <Badge tone="red">{p.pauseIsAuto ? 'pausa automática' : 'pausa manual'}</Badge>}
                {p.consecutiveFailures !== undefined && p.autoPauseErrorThreshold !== undefined && (
                  <Badge tone="gray">falhas consecutivas: {p.consecutiveFailures}/{p.autoPauseErrorThreshold}</Badge>
                )}
                {p.canStartRealProduction === false && <Badge tone="amber">produções reais bloqueadas</Badge>}
              </div>
              <div className="cell-sub" style={{ marginTop: 4, whiteSpace: 'normal' }}>
                {p.paused && p.pauseReason ? <>Motivo da pausa: {p.pauseReason}</> : 'Novas produções reais podem ser iniciadas dentro dos limites.'}
                {p.blockReason && <> · Bloqueio atual: {p.blockReason}</>}
              </div>
            </div>
            <div className="flex gap-8 wrap">
              {p.paused
                ? <button className="btn btn-sm btn-primary" disabled={saving} onClick={() => pauseAction('resume')}><CheckCircle2 size={13} /> Retomar automação</button>
                : <button className="btn btn-sm btn-amber" disabled={saving} onClick={() => setPauseModal(true)}><Ban size={13} /> Pausar automação</button>}
            </div>
          </div>
        </div>
        <div className="alert alert-info mb-16" style={{ fontSize: 12.5 }}>
          <AlertTriangle size={15} />
          <div>
            Alterações são auditadas em <a href="/logs">Logs</a>. Ao salvar, o servidor reavalia pausas automáticas: aumentar o orçamento pode liberar a automação; reduzir abaixo do gasto atual pode pausá-la. Variáveis de ambiente (chaves de API, banco, JWT, workers) <strong>não</strong> são editáveis aqui — veja a aba <strong>Integrações e ambiente</strong>.
          </div>
        </div>

        {groups.map((g) => (
          <div key={g} className="mb-16">
            <div className="field-label mb-8" style={{ fontSize: 12 }}>{g}</div>
            <div className="flex flex-col gap-8">
              {items.filter((i) => i.group === g).map((it) => {
                const val = draft[it.key] ?? '';
                const changed = val !== (original[it.key] ?? '');
                return (
                  <div key={it.key} className="setting-row" style={{ display: 'grid', gridTemplateColumns: 'minmax(0, 1.3fr) minmax(0, 1fr)', gap: 16, alignItems: 'center', padding: '10px 12px', border: `1px solid ${changed ? 'var(--green-line)' : 'var(--line)'}`, borderRadius: 10, background: 'var(--panel-2)' }}>
                    <div>
                      <div className="flex items-center gap-8 wrap">
                        <span style={{ fontWeight: 600, fontSize: 13.5 }}>{it.label}</span>
                        {changed && <Badge tone="green">alterado</Badge>}
                      </div>
                      <div className="cell-sub" style={{ marginTop: 3, whiteSpace: 'normal' }}>{it.description} <span className="mono dim">({it.key})</span></div>
                    </div>
                    <div className="flex items-center justify-end gap-8 wrap">
                      {it.type === 'bool' ? (
                        <Toggle checked={boolOf(val)} onChange={(v) => setValue(it.key, v ? 'true' : 'false')} label={boolOf(val) ? 'Ativado' : 'Desativado'} />
                      ) : (
                        <>
                          <input
                            className="input mono"
                            style={{ maxWidth: 150, textAlign: 'right' }}
                            type="number"
                            inputMode="decimal"
                            min={it.min ?? undefined}
                            max={it.max ?? undefined}
                            step={it.step ?? (it.type === 'int' ? 1 : 'any')}
                            value={val}
                            onChange={(e) => setValue(it.key, e.target.value)}
                          />
                          {it.unit && <span className="muted" style={{ fontSize: 12, minWidth: 34 }}>{it.unit}</span>}
                        </>
                      )}
                    </div>
                  </div>
                );
              })}
            </div>
          </div>
        ))}

        <div className="flex items-center justify-between gap-12 wrap" style={{ position: 'sticky', bottom: 0, padding: '12px 0 2px', background: 'linear-gradient(180deg, transparent, var(--panel) 40%)' }}>
          <span className="muted" style={{ fontSize: 12.5 }}>
            {q.data.lastUpdatedAt ? <>Última alteração: {fmtDateTime(q.data.lastUpdatedAt)} ({fmtRelative(q.data.lastUpdatedAt)})</> : 'Nenhuma alteração registrada.'}
            {dirtyKeys.length > 0 && <> · <span className="text-amber">{dirtyKeys.length} alteração(ões) não salva(s)</span></>}
          </span>
          <div className="flex gap-8">
            <button className="btn" disabled={dirtyKeys.length === 0 || saving} onClick={() => setDraft({ ...original })}><Undo2 size={14} /> Descartar</button>
            <button className="btn btn-primary" disabled={dirtyKeys.length === 0 || saving} onClick={save}>{saving ? <span className="spinner" /> : <Save size={14} />} Salvar configurações</button>
          </div>
        </div>
      </div>

      {pauseModal && (
        <PauseModal busy={saving} onClose={() => setPauseModal(false)} onConfirm={(reason) => pauseAction('pause', reason)} />
      )}
    </>
  );
}

function PauseModal({ busy, onClose, onConfirm }: { busy: boolean; onClose: () => void; onConfirm: (reason: string) => void }) {
  const [reason, setReason] = useState('');
  return (
    <div style={{ position: 'fixed', inset: 0, background: 'rgba(0,0,0,0.65)', display: 'grid', placeItems: 'center', zIndex: 70, padding: 16 }} onClick={(e) => { if (e.target === e.currentTarget) onClose(); }}>
      <div className="card" style={{ width: 'min(480px, 100%)', background: 'var(--panel)' }}>
        <div className="card-head"><div><div className="card-title">Pausar automação</div><div className="card-sub">Enquanto pausada, nenhuma nova produção real ou publicação real será iniciada. Produções já em andamento terminam normalmente.</div></div></div>
        <div className="card-body">
          <Field label="Motivo (opcional)" hint="Registrado nos logs e exibido no painel.">
            <textarea className="textarea" rows={3} value={reason} onChange={(e) => setReason(e.target.value)} maxLength={300} placeholder="Ex.: manutenção programada ou revisão de custos" autoFocus />
          </Field>
          <div className="flex justify-end gap-8 mt-12">
            <button className="btn" onClick={onClose} disabled={busy}>Cancelar</button>
            <button className="btn btn-amber" onClick={() => onConfirm(reason)} disabled={busy}>{busy ? <span className="spinner" /> : <Ban size={14} />} Pausar agora</button>
          </div>
        </div>
      </div>
    </div>
  );
}

// ---------------------------------------------------------------------------------------
function IntegrationsTab() {
  const qc = useQueryClient();
  const toast = useToast();
  const q = useQuery({ queryKey: ['settings-integrations'], queryFn: () => api<ConfigStatus>('/settings/integrations'), refetchInterval: 30000 });
  const testDb = async () => {
    try {
      const res = await api<any>('/health');
      const db = res.components?.database;
      toast.push(res.status === 'healthy' ? 'success' : 'info', `Health: ${res.status}. Banco: ${db?.ok ? 'conectado' : 'falha'} (${db?.latencyMs ?? '—'} ms) · storage: ${res.components?.storage?.ok ? 'ok' : 'falha'} · ffmpeg: ${res.components?.ffmpeg?.ok ? 'ok' : 'ausente'}.`);
      q.refetch();
    } catch (err) {
      // 503 retorna ProblemDetails com detail; o health pode estar degradado.
      toast.push('error', `Health degradado: ${errorMessage(err)}`);
      q.refetch();
    }
  };

  if (q.isLoading) return <div className="card-body"><LoadingBlock label="Verificando integrações…" /></div>;
  if (q.isError) return <div className="card-body"><ErrorAlert error={q.error} onRetry={() => q.refetch()} /></div>;
  const c = q.data!;
  const core = c.integrations ?? [];
  const configuredGroups = c.groups.filter((g) => g.providers.some((p) => p.isConfigured && !p.isDemo)).length;
  const configuredPublishers = c.publishers.filter((p) => p.configured).length;

  return (
    <div className="card-body">
      <div className="flex items-center justify-between gap-8 mb-12 wrap">
        <div className="muted" style={{ fontSize: 12.5 }}>Diagnóstico em tempo real do ambiente. Nenhum valor secreto é exibido — apenas se a variável está presente e o que falta configurar.</div>
        <div className="flex gap-8">
          <a href="/api/health" target="_blank" rel="noreferrer" className="btn btn-sm"><Terminal size={13} /> /api/health</a>
          <button className="btn btn-sm" onClick={testDb}>Testar banco</button>
          <button className="btn btn-sm" onClick={() => { q.refetch(); toast.push('info', 'Diagnóstico atualizado.'); }} disabled={q.isFetching}><RefreshCw size={13} className={q.isFetching ? 'spin' : ''} /> Atualizar</button>
        </div>
      </div>

      <div className="grid grid-4 mb-16" style={{ gap: 12 }}>
        <StatusTile ok={c.databaseConfigured} icon={<Database size={16} />} title="Banco de dados (Neon)" detail={c.databaseDescription || 'não configurado'} note={c.databaseConfigured ? 'PostgreSQL via Neon com SSL obrigatório. Aplicação usa a URL pooled.' : 'Configure DATABASE_URL (pooled) e DATABASE_URL_UNPOOLED (migrations) no .env.'} />
        <StatusTile ok={c.ffmpegAvailable} icon={<Server size={16} />} title="FFmpeg" detail={c.ffmpegAvailable ? 'disponível' : 'ausente'} note={c.ffmpegAvailable ? (c.ffmpegVersion || '').slice(0, 90) : 'Instale o FFmpeg ou defina FFMPEG_PATH/FFPROBE_PATH para renderizar vídeos.'} />
        <StatusTile ok={c.workersEnabled} icon={<Settings2 size={16} />} title="Workers em segundo plano" detail={c.workersEnabled ? 'ativos' : 'desativados'} note={`Production, Publication, Analytics e Scheduler${c.autoMigrate ? ' · migrations automáticas no boot' : ''}`} />
        <StatusTile ok={c.demoModeSetting} icon={<ShieldCheck size={16} />} title="Modo demonstração" detail={c.demoModeSetting ? 'habilitado' : 'desabilitado'} note={c.demoModeSetting ? 'Produções [DEMO] permitidas com custo real zero.' : 'Ative em Parâmetros para permitir produções simuladas.'} />
      </div>

      {core.length > 0 && (
        <SectionCard title="Serviços e recursos" subtitle="Integrações de base detectadas pelo servidor" className="mb-16" pad={false}>
          <div className="table-wrap">
            <table className="tbl">
              <thead><tr><th>Recurso</th><th>Categoria</th><th>Status</th><th>Detalhe</th></tr></thead>
              <tbody>
                {core.map((it) => (
                  <tr key={it.key}>
                    <td><div className="cell-main">{it.name}</div><div className="cell-sub mono">{it.key}</div></td>
                    <td><Badge tone="gray">{INTEGRATION_CATEGORY[it.category] ?? it.category}</Badge></td>
                    <td>{it.isConfigured ? <Badge tone="green"><CheckCircle2 size={11} /> configurado</Badge> : <Badge tone="amber"><CircleAlert size={11} /> ausente</Badge>}</td>
                    <td style={{ maxWidth: 480 }}><div className="cell-sub" style={{ marginTop: 0, whiteSpace: 'normal', color: 'var(--text-2)' }}>{it.detail || '—'}</div></td>
                  </tr>
                ))}
              </tbody>
            </table>
          </div>
        </SectionCard>
      )}

      <div className="flex items-center justify-between gap-8 mb-8 wrap">
        <div className="field-label" style={{ fontSize: 12 }}>Provedores de IA ({configuredGroups}/{c.groups.length} categorias com provedor real configurado)</div>
      </div>
      <div className="grid grid-2 mb-16" style={{ gap: 12 }}>
        {c.groups.map((g) => {
          const hasReal = g.providers.some((p) => p.isConfigured && !p.isDemo);
          return (
            <div key={g.key} className="reco">
              <div className="flex items-start gap-10">
                <div className="grow">
                  <div className="flex items-center gap-8 wrap">
                    <strong style={{ fontSize: 13.5 }}>{g.name}</strong>
                    {hasReal ? <Badge tone="green">provedor real pronto</Badge> : <Badge tone="amber">somente demo / ausente</Badge>}
                    {g.selected && <span className="chip mono">selecionado: {g.selected}</span>}
                  </div>
                  <div className="cell-sub" style={{ marginTop: 4, whiteSpace: 'normal' }}>{g.description}</div>
                </div>
              </div>
              {g.note && <div className="alert alert-info" style={{ fontSize: 11.5, padding: '6px 9px' }}><AlertTriangle size={13} /><div>{g.note}</div></div>}
              <div className="flex flex-col gap-6 mt-4">
                {g.providers.map((p) => (
                  <div key={`${p.kind}-${p.name}`} className="flex items-start gap-8" style={{ padding: '6px 8px', borderRadius: 8, background: 'rgba(255,255,255,0.02)', border: '1px solid var(--line-soft)' }}>
                    {p.isConfigured ? <CheckCircle2 size={14} className="text-green" style={{ marginTop: 2, flex: 'none' }} /> : <XCircle size={14} className="dim" style={{ marginTop: 2, flex: 'none' }} />}
                    <div className="grow" style={{ minWidth: 0 }}>
                      <div className="flex items-center gap-6 wrap">
                        <span className="mono" style={{ fontSize: 12, fontWeight: 600 }}>{p.name}</span>
                        {p.isDemo && <Badge tone="violet">demo (simulado)</Badge>}
                        {p.isConfigured && !p.isDemo && <Badge tone="green">configurado</Badge>}
                      </div>
                      {!p.isConfigured && p.missingConfiguration.length > 0 && (
                        <div className="flex gap-4 wrap mt-4">
                          {p.missingConfiguration.map((m) => <span key={m} className="chip mono" title="Variável/condição ausente no ambiente">{m}</span>)}
                        </div>
                      )}
                    </div>
                  </div>
                ))}
              </div>
            </div>
          );
        })}
      </div>

      <div className="field-label mb-8" style={{ fontSize: 12 }}>Publicação oficial ({configuredPublishers}/{c.publishers.length} plataformas configuradas)</div>
      <div className="grid grid-3 mb-8" style={{ gap: 12 }}>
        {c.publishers.map((p) => (
          <div key={p.platform} className="reco">
            <div className="flex items-center gap-8">
              <strong style={{ fontSize: 13.5 }} className="grow">{p.name}</strong>
              {p.configured ? <Badge tone="green">configurado</Badge> : <Badge tone="amber">não configurado</Badge>}
            </div>
            {!p.configured && p.missingConfiguration.length > 0 && (
              <div><div className="field-label mb-4" style={{ fontSize: 10.5 }}>Variáveis ausentes</div><div className="flex gap-4 wrap">{p.missingConfiguration.map((m) => <span key={m} className="chip mono">{m}</span>)}</div></div>
            )}
            {p.redirectUri && (
              <div>
                <div className="field-label mb-4" style={{ fontSize: 10.5 }}>URI de redirecionamento OAuth</div>
                <div className="flex items-center gap-6"><span className="code-line grow truncate" title={p.redirectUri}>{p.redirectUri}</span><CopyButton text={p.redirectUri} /></div>
              </div>
            )}
            {p.approvalNote && <div className="muted" style={{ fontSize: 11.5, lineHeight: 1.5 }}>{p.approvalNote}</div>}
          </div>
        ))}
      </div>
      <div className="alert alert-warn" style={{ fontSize: 12.5 }}>
        <ShieldAlert size={15} />
        <div>
          As credenciais são lidas <strong>somente de variáveis de ambiente</strong> (arquivo <span className="mono">.env.local</span> ou <span className="mono">.env</span> na raiz do projeto, ou variáveis do processo). Nunca são armazenadas no banco em texto puro nem enviadas ao frontend. Tokens OAuth das contas conectadas são criptografados com AES-256-GCM usando <span className="mono">TOKEN_ENCRYPTION_KEY</span> (ou <span className="mono">JWT_SECRET</span> como fallback). Após alterar o ambiente, reinicie a API.
        </div>
      </div>
      <div className="dim mt-8" style={{ fontSize: 11.5 }}>Veja <a href="/docs" onClick={(e) => { e.preventDefault(); window.alert('Consulte docs/CREDENTIALS.md e docs/NEON_SETUP.md no repositório para o passo a passo de cada credencial e aprovação externa.'); }}>docs/CREDENTIALS.md</a> e o checklist de aprovações (Google/YouTube, Meta/Instagram, TikTok) no repositório.</div>
    </div>
  );
}

function StatusTile({ ok, icon, title, detail, note }: { ok: boolean; icon: ReactNode; title: string; detail: string; note: string }) {
  const tone: Tone = ok ? 'green' : 'amber';
  return (
    <div className="reco">
      <div className="flex items-center gap-8">
        <div className="agent-symbol" style={!ok ? { color: 'var(--amber)', borderColor: 'rgba(247,185,85,0.35)', background: 'var(--amber-soft)' } : undefined}>{icon}</div>
        <div className="grow" style={{ minWidth: 0 }}>
          <div style={{ fontWeight: 700, fontSize: 13 }}>{title}</div>
          <div className="flex items-center gap-6" style={{ fontSize: 12 }}><Badge tone={tone}>{detail}</Badge></div>
        </div>
      </div>
      <div className="muted" style={{ fontSize: 11.5, lineHeight: 1.5, wordBreak: 'break-word' }}>{note}</div>
    </div>
  );
}

// ---------------------------------------------------------------------------------------
function SecurityTab() {
  const { user } = useAuth();
  const toast = useToast();
  const [current, setCurrent] = useState('');
  const [next, setNext] = useState('');
  const [confirm, setConfirm] = useState('');
  const [busy, setBusy] = useState(false);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (!current) { toast.push('error', 'Informe a senha atual.'); return; }
    if (next.length < 10) { toast.push('error', 'A nova senha deve ter pelo menos 10 caracteres.'); return; }
    if (next !== confirm) { toast.push('error', 'A confirmação da nova senha não confere.'); return; }
    if (next === current) { toast.push('error', 'A nova senha deve ser diferente da senha atual.'); return; }
    setBusy(true);
    try {
      const res = await api<{ message: string }>('/auth/change-password', { method: 'POST', body: { currentPassword: current, newPassword: next } });
      toast.push('success', res.message || 'Senha alterada com sucesso.');
      setCurrent(''); setNext(''); setConfirm('');
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <div className="card-body">
      <div className="grid grid-2" style={{ gap: 16 }}>
        <SectionCard title={<><ShieldCheck size={15} className="text-green" /> Conta administrativa</>} subtitle="Sessão atual">
          <dl className="kv">
            <dt>Nome</dt><dd>{user?.name || '—'}</dd>
            <dt>E-mail</dt><dd>{user?.email || '—'}</dd>
            <dt>Perfil</dt><dd><Badge tone="green">{user?.role || 'Admin'}</Badge></dd>
            <dt>Último login</dt><dd>{user?.lastLoginAt ? fmtDateTime(user.lastLoginAt) : '—'}</dd>
            {user?.createdAt && <><dt>Conta criada</dt><dd>{fmtDateTime(user.createdAt)}</dd></>}
          </dl>
          <div className="divider" />
          <div className="field-label mb-8">Como a autenticação funciona</div>
          <ul className="muted" style={{ fontSize: 12.5, lineHeight: 1.65, paddingLeft: 18, margin: 0 }}>
            <li>Login com e-mail e senha; senhas armazenadas com <strong>PBKDF2-HMAC-SHA256</strong> (210.000 iterações, salt único).</li>
            <li>Sessão via <strong>JWT</strong> assinado com <span className="mono">JWT_SECRET</span>, expiração de 12 horas, emitido apenas para o painel administrativo.</li>
            <li>O token fica no <span className="mono">localStorage</span> do navegador (chave <span className="mono">nexus_token</span>) e é enviado no cabeçalho <span className="mono">Authorization</span>; em 401 a sessão é encerrada automaticamente.</li>
            <li>Todas as rotas <span className="mono">/api/*</span> exigem autenticação, exceto login, diagnóstico público <span className="mono">/api/config/status</span>, health e mídia (stream/conteúdo de assets).</li>
            <li>Ao alterar a senha, as sessões já emitidas continuam válidas até expirar (12 h). Para invalidar todas imediatamente, altere <span className="mono">JWT_SECRET</span> no ambiente e reinicie a API.</li>
          </ul>
        </SectionCard>

        <SectionCard title={<><KeyRound size={15} className="text-green" /> Alterar senha</>} subtitle="Mínimo de 10 caracteres">
          <form onSubmit={submit} className="flex flex-col gap-12">
            <Field label="Senha atual *">
              <input className="input" type="password" autoComplete="current-password" value={current} onChange={(e) => setCurrent(e.target.value)} required maxLength={200} />
            </Field>
            <Field label="Nova senha *" hint="Use uma senha longa e única. Recomendado: 16+ caracteres ou frase-senha.">
              <input className="input" type="password" autoComplete="new-password" value={next} onChange={(e) => setNext(e.target.value)} required minLength={10} maxLength={200} />
            </Field>
            <Field label="Confirmar nova senha *" error={confirm && next !== confirm ? 'As senhas não conferem.' : null}>
              <input className="input" type="password" autoComplete="new-password" value={confirm} onChange={(e) => setConfirm(e.target.value)} required minLength={10} maxLength={200} />
            </Field>
            {next && (
              <div className="flex items-center gap-6" style={{ fontSize: 12 }}>
                <span className={`dot ${next.length >= 16 ? 'green' : next.length >= 10 ? 'amber' : 'red'}`} />
                <span className="muted">{next.length} caractere(s) — {next.length < 10 ? 'insuficiente' : next.length < 16 ? 'aceitável; recomendado 16+' : 'forte'}</span>
              </div>
            )}
            <div className="flex justify-end gap-8 mt-4">
              <button type="button" className="btn" disabled={busy || (!current && !next && !confirm)} onClick={() => { setCurrent(''); setNext(''); setConfirm(''); }}><Undo2 size={14} /> Limpar</button>
              <button type="submit" className="btn btn-primary" disabled={busy || !current || next.length < 10 || next !== confirm}>{busy ? <span className="spinner" /> : <Check size={14} />} Alterar senha</button>
            </div>
          </form>
          <div className="alert alert-info mt-16" style={{ fontSize: 12 }}>
            <AlertTriangle size={14} />
            <div>A senha inicial foi definida por <span className="mono">ADMIN_PASSWORD</span> na criação do banco (seed). Se você ainda usa a senha inicial, altere-a agora e remova <span className="mono">ADMIN_PASSWORD</span> do ambiente de produção após o primeiro acesso.</div>
          </div>
        </SectionCard>
      </div>
      <div className="alert alert-warn mt-16" style={{ fontSize: 12.5 }}>
        <ShieldAlert size={15} />
        <div>
          <strong>Segredos nunca saem do servidor.</strong> Chaves de API, <span className="mono">DATABASE_URL</span>, <span className="mono">JWT_SECRET</span>, <span className="mono">TOKEN_ENCRYPTION_KEY</span>, <span className="mono">ADMIN_PASSWORD</span> e tokens OAuth não são exibidos em nenhuma tela, log ou resposta da API. Tokens de contas sociais são criptografados no banco (AES-256-GCM). Em produção, use HTTPS obrigatoriamente e restrinja o acesso ao painel.
        </div>
      </div>
    </div>
  );
}
