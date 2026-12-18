import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { Link } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  Activity, BarChart3, Bot, CircleDollarSign, Clapperboard, Clock, FileSearch, FileText, Mic, Palette, Pencil, Play, RefreshCw,
  Search, Send, Settings2, ShieldCheck, Sparkles, Timer, TrendingUp,
} from 'lucide-react';
import { api, errorMessage, type Paged } from '../lib/api';
import { fmtDateTime, fmtMs, fmtNumber, fmtPercent, fmtRelative, fmtUsd } from '../lib/format';
import {
  Badge, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, Modal, PageHead, Pagination, SectionCard, StatCard, StatusBadge,
  Tabs, Toggle, useToast,
} from '../components/ui';
import { ExecutionsTable } from './Producao';

type AgentStats = {
  executions: number; succeeded: number; failed: number; running: number; successRate: number | null; totalCostUsd: number; avgDurationMs: number | null;
};
type Agent = {
  id: string; type: string; typeLabel: string; name: string; description: string; provider: string; model: string;
  isEnabled: boolean; maxRetries: number; timeoutSeconds: number; temperature: number; systemPrompt: string;
  lastRunAt: string | null; configJson?: string | null; createdAt: string; updatedAt: string; stats: AgentStats;
};
type ProviderOptions = Record<string, string[]>;

const AGENT_ICONS: Record<string, typeof Bot> = {
  Research: FileSearch, Script: FileText, ArtDirector: Palette, Voice: Mic, Video: Clapperboard,
  QualityControl: ShieldCheck, Publisher: Send, Analytics: BarChart3, Analyst: TrendingUp,
};

const PROVIDER_LABEL: Record<string, string> = {
  auto: 'Automático (preferir provedor real configurado)', openai: 'OpenAI', anthropic: 'Anthropic', ollama: 'Ollama (local)',
  wikipedia: 'Wikipédia', tavily: 'Tavily', brave: 'Brave Search', elevenlabs: 'ElevenLabs', stability: 'Stability AI',
};

const EXEC_STATUS: Record<string, { label: string; tone: 'green' | 'red' | 'amber' | 'blue' | 'gray' }> = {
  Running: { label: 'Em execução', tone: 'amber' },
  Succeeded: { label: 'Concluída', tone: 'green' },
  Failed: { label: 'Falhou', tone: 'red' },
  Cancelled: { label: 'Cancelada', tone: 'gray' },
  TimedOut: { label: 'Tempo esgotado', tone: 'amber' },
};

function optionsFor(agent: Agent, opts: ProviderOptions): string[] {
  const base: string[] = (() => {
    switch (agent.type) {
      case 'Research': return opts.research ?? [];
      case 'Voice': return opts.voice ?? [];
      case 'ArtDirector': return Array.from(new Set([...(opts.llm ?? []), ...(opts.image ?? [])]));
      case 'Script': case 'Analyst': return opts.llm ?? [];
      default: return opts.fixed ?? ['auto'];
    }
  })();
  return base.includes(agent.provider) || !agent.provider ? base : [agent.provider, ...base];
}

export default function Agentes() {
  const qc = useQueryClient();
  const toast = useToast();
  const [tab, setTab] = useState<'agents' | 'executions'>('agents');
  const [editing, setEditing] = useState<Agent | null>(null);
  const [execAgentId, setExecAgentId] = useState('');
  const [execStatus, setExecStatus] = useState('');
  const [execQ, setExecQ] = useState('');
  const [execQDebounced, setExecQDebounced] = useState('');
  const [execPage, setExecPage] = useState(1);
  useEffect(() => { const t = window.setTimeout(() => { setExecQDebounced(execQ); setExecPage(1); }, 350); return () => window.clearTimeout(t); }, [execQ]);
  useEffect(() => { setExecPage(1); }, [execAgentId, execStatus]);

  const agents = useQuery({
    queryKey: ['agents'],
    queryFn: () => api<{ items: Agent[]; providerOptions: ProviderOptions }>('/agents'),
    refetchInterval: 15000,
  });

  const execs = useQuery({
    queryKey: ['agent-executions', { execAgentId, execStatus, execQDebounced, execPage }],
    queryFn: () => {
      const sp = new URLSearchParams();
      if (execAgentId) sp.set('agentId', execAgentId);
      if (execStatus) sp.set('status', execStatus);
      if (execQDebounced) sp.set('q', execQDebounced);
      sp.set('page', String(execPage)); sp.set('pageSize', '15');
      return api<Paged<any>>(`/agents/executions?${sp.toString()}`);
    },
    enabled: tab === 'executions',
    refetchInterval: tab === 'executions' ? 5000 : false,
  });

  const items = agents.data?.items ?? [];
  const totals = useMemo(() => {
    const executions = items.reduce((a, x) => a + x.stats.executions, 0);
    const succeeded = items.reduce((a, x) => a + x.stats.succeeded, 0);
    const failed = items.reduce((a, x) => a + x.stats.failed, 0);
    const running = items.reduce((a, x) => a + x.stats.running, 0);
    const cost = items.reduce((a, x) => a + x.stats.totalCostUsd, 0);
    const rate = succeeded + failed > 0 ? (succeeded * 100) / (succeeded + failed) : null;
    return { executions, succeeded, failed, running, cost, rate };
  }, [items]);

  const toggleAgent = async (a: Agent, enabled: boolean) => {
    try {
      await api(`/agents/${a.id}`, { method: 'PUT', body: { isEnabled: enabled } });
      toast.push('success', `Agente "${a.name}" ${enabled ? 'ativado' : 'desativado'}.`);
      qc.invalidateQueries({ queryKey: ['agents'] });
    } catch (err) {
      toast.push('error', errorMessage(err));
    }
  };

  return (
    <>
      <PageHead
        title="Agentes de IA"
        desc="Cada etapa do pipeline é executada por um agente configurável: provedor, modelo, tentativas, tempo limite, temperatura e prompt de sistema. Execuções, custos e falhas são auditados."
        actions={<button className="btn" onClick={() => { agents.refetch(); if (tab === 'executions') execs.refetch(); }} disabled={agents.isFetching}><RefreshCw size={14} className={agents.isFetching ? 'spin' : ''} /> Atualizar</button>}
      />

      <div className="grid grid-5 mb-16">
        <StatCard label="Agentes" value={items.length} icon={<Bot size={15} />} hint={`${items.filter((a) => a.isEnabled).length} ativos · ${items.filter((a) => !a.isEnabled).length} desativados`} />
        <StatCard label="Execuções totais" value={fmtNumber(totals.executions)} icon={<Activity size={15} />} tone="blue" hint={`${totals.running} em execução agora`} />
        <StatCard label="Taxa de sucesso" value={totals.rate === null ? '—' : fmtPercent(totals.rate)} icon={<ShieldCheck size={15} />} tone={totals.rate !== null && totals.rate < 80 ? 'amber' : 'green'} hint={`${totals.succeeded} concluídas · ${totals.failed} falhas`} />
        <StatCard label="Custo dos agentes" value={fmtUsd(totals.cost)} icon={<CircleDollarSign size={15} />} tone="amber" hint="valores demo não geram cobrança real" />
        <StatCard label="Última execução" value={<span style={{ fontSize: 16 }}>{items.map((a) => a.lastRunAt).filter(Boolean).sort().reverse()[0] ? fmtRelative(items.map((a) => a.lastRunAt).filter(Boolean).sort().reverse()[0]) : '—'}</span>} icon={<Timer size={15} />} tone="violet" hint="entre todos os agentes" />
      </div>

      <div className="card">
        <div style={{ padding: '8px 16px 0' }}>
          <Tabs
            active={tab}
            onChange={(t) => setTab(t as 'agents' | 'executions')}
            tabs={[{ id: 'agents', label: <><Bot size={14} /> Agentes</>, count: items.length }, { id: 'executions', label: <><Activity size={14} /> Histórico de execuções</> }]}
          />
        </div>
        {tab === 'agents' ? (
          <div className="card-body">
            {agents.isLoading ? <LoadingBlock /> : agents.isError ? <ErrorAlert error={agents.error} onRetry={() => agents.refetch()} /> : items.length === 0 ? (
              <EmptyState icon={<Bot size={30} />} title="Nenhum agente cadastrado" />
            ) : (
              <div className="grid grid-3" style={{ gap: 14 }}>
                {items.map((a) => {
                  const Icon = AGENT_ICONS[a.type] ?? Bot;
                  const st = a.stats;
                  return (
                    <article key={a.id} className={`card agent-card ${a.isEnabled ? '' : 'disabled'}`} onClick={() => setEditing(a)}>
                      <div className="flex items-start gap-12">
                        <div className="agent-symbol"><Icon size={18} /></div>
                        <div className="grow">
                          <div className="flex items-center gap-8 wrap">
                            <span style={{ fontWeight: 700, fontSize: 14.5 }}>{a.name}</span>
                            <Badge tone="gray">{a.typeLabel}</Badge>
                            {!a.isEnabled && <Badge tone="red">desativado</Badge>}
                          </div>
                          <div className="cell-sub" style={{ marginTop: 3 }}>{a.description}</div>
                        </div>
                        <button className="btn btn-sm btn-ghost btn-icon" title="Configurar agente" onClick={(e) => { e.stopPropagation(); setEditing(a); }}><Pencil size={13} /></button>
                      </div>

                      <div className="flex gap-6 wrap">
                        <Badge tone={a.provider === 'auto' ? 'green' : 'blue'}><Settings2 size={11} /> {a.provider}{a.model ? ` · ${a.model}` : ''}</Badge>
                        <Badge tone="gray">{a.timeoutSeconds}s timeout</Badge>
                        <Badge tone="gray">{a.maxRetries} tentativa(s)</Badge>
                        <Badge tone="gray">temp {a.temperature}</Badge>
                      </div>

                      <div className="grid grid-4" style={{ gap: 6 }}>
                        <div className="reco" style={{ padding: '7px 9px' }}><div className="stat-label">Execuções</div><div style={{ fontWeight: 800, fontSize: 16 }}>{st.executions}</div></div>
                        <div className="reco" style={{ padding: '7px 9px' }}><div className="stat-label">Sucesso</div><div style={{ fontWeight: 800, fontSize: 16 }} className={st.successRate === null ? '' : st.successRate >= 90 ? 'text-green' : st.successRate >= 70 ? 'text-amber' : 'text-red'}>{st.successRate === null ? '—' : `${st.successRate}%`}</div></div>
                        <div className="reco" style={{ padding: '7px 9px' }}><div className="stat-label">Falhas</div><div style={{ fontWeight: 800, fontSize: 16 }} className={st.failed > 0 ? 'text-red' : ''}>{st.failed}</div></div>
                        <div className="reco" style={{ padding: '7px 9px' }}><div className="stat-label">Custo</div><div style={{ fontWeight: 800, fontSize: 16 }}>{fmtUsd(st.totalCostUsd)}</div></div>
                      </div>

                      <div className="flex items-center justify-between gap-8" onClick={(e) => e.stopPropagation()}>
                        <span className="muted" style={{ fontSize: 11.5 }}>
                          {a.lastRunAt ? <>última execução {fmtRelative(a.lastRunAt)}</> : 'nunca executado'}
                          {st.avgDurationMs !== null && <> · média {fmtMs(st.avgDurationMs)}</>}
                        </span>
                        <Toggle checked={a.isEnabled} onChange={(v) => toggleAgent(a, v)} label={<span style={{ fontSize: 12 }}>{a.isEnabled ? 'ativo' : 'inativo'}</span>} />
                      </div>
                    </article>
                  );
                })}
              </div>
            )}
            <div className="alert alert-info mt-16" style={{ fontSize: 12.5 }}>
              <Sparkles size={15} />
              <div>
                Em <strong>produções [DEMO]</strong> o pipeline usa provedores simulados locais, independentemente do provedor configurado aqui. Em <strong>produções reais</strong>, o valor <span className="mono">auto</span> escolhe o primeiro provedor real configurado no ambiente; provedores explícitos sem credenciais causam falha clara (sem cair para demo). Agentes desativados bloqueiam a etapa correspondente.
              </div>
            </div>
          </div>
        ) : (
          <div className="card-body">
            <div className="filters mb-12">
              <Field label="Buscar" className="grow">
                <div style={{ position: 'relative', minWidth: 220 }}>
                  <Search size={14} style={{ position: 'absolute', left: 10, top: 9, color: 'var(--dim)' }} />
                  <input className="input input-sm" style={{ paddingLeft: 32 }} placeholder="Entrada ou saída da execução…" value={execQ} onChange={(e) => setExecQ(e.target.value)} />
                </div>
              </Field>
              <Field label="Agente">
                <select className="select select-sm" value={execAgentId} onChange={(e) => setExecAgentId(e.target.value)}>
                  <option value="">Todos</option>
                  {items.map((a) => <option key={a.id} value={a.id}>{a.name}</option>)}
                </select>
              </Field>
              <Field label="Status">
                <select className="select select-sm" value={execStatus} onChange={(e) => setExecStatus(e.target.value)}>
                  <option value="">Todos</option>
                  {Object.entries(EXEC_STATUS).map(([k, v]) => <option key={k} value={k}>{v.label}</option>)}
                </select>
              </Field>
              <button className="btn btn-sm" onClick={() => execs.refetch()} disabled={execs.isFetching}><RefreshCw size={13} className={execs.isFetching ? 'spin' : ''} /> Atualizar</button>
            </div>
            {execs.isLoading ? <LoadingBlock /> : execs.isError ? <ErrorAlert error={execs.error} onRetry={() => execs.refetch()} /> : !execs.data || execs.data.items.length === 0 ? (
              <EmptyState icon={<Activity size={28} />} title="Nenhuma execução encontrada">As execuções dos agentes aparecem aqui conforme as produções rodam.</EmptyState>
            ) : (
              <>
                <div className="table-wrap" style={{ border: '1px solid var(--line)', borderRadius: 10 }}>
                  <table className="tbl">
                    <thead><tr><th>Agente</th><th>Status</th><th>Produção</th><th>Entrada</th><th>Saída</th><th className="right">Tokens</th><th className="right">Custo</th><th className="right">Duração</th><th className="right">Início</th></tr></thead>
                    <tbody>
                      {execs.data.items.map((e: any) => (
                        <tr key={e.id}>
                          <td><div className="cell-main">{e.agentName}</div><div className="cell-sub">{e.agentTypeLabel || e.agentType} · tentativa {e.attempt}</div></td>
                          <td>
                            <StatusBadge status={e.status} label={e.statusLabel || EXEC_STATUS[e.status]?.label} tone={EXEC_STATUS[e.status]?.tone} />
                            {e.errorMessage && <div className="cell-sub" style={{ color: 'var(--red)', maxWidth: 220, whiteSpace: 'normal' }}>{e.errorMessage}</div>}
                          </td>
                          <td>{e.productionId ? <Link to={`/producao/${e.productionId}`} className="chip">{e.productionRef || e.productionId.slice(0, 8)}</Link> : <span className="dim">—</span>}</td>
                          <td style={{ maxWidth: 200 }}><div className="cell-sub" style={{ marginTop: 0, color: 'var(--text-2)', whiteSpace: 'normal' }}>{e.inputSummary || '—'}</div></td>
                          <td style={{ maxWidth: 240 }}><div className="cell-sub" style={{ marginTop: 0, color: 'var(--text-2)', whiteSpace: 'normal' }}>{e.outputSummary || '—'}</div></td>
                          <td className="right mono" style={{ fontSize: 11.5 }}>{e.tokensIn + e.tokensOut > 0 ? `${fmtNumber(e.tokensIn)} / ${fmtNumber(e.tokensOut)}` : '—'}</td>
                          <td className="right mono" style={{ fontSize: 11.5 }}>{e.costUsd > 0 ? fmtUsd(e.costUsd) : '—'}</td>
                          <td className="right mono" style={{ fontSize: 11.5 }}>{fmtMs(e.durationMs)}</td>
                          <td className="right nowrap muted" style={{ fontSize: 12 }}>{fmtDateTime(e.startedAt)}</td>
                        </tr>
                      ))}
                    </tbody>
                  </table>
                </div>
                <Pagination page={execs.data.page} totalPages={execs.data.totalPages} total={execs.data.total} pageSize={execs.data.pageSize} onPage={setExecPage} />
              </>
            )}
          </div>
        )}
      </div>

      <AgentModal agent={editing} options={agents.data?.providerOptions ?? {}} onClose={() => setEditing(null)} />
    </>
  );
}

// ---------------------------------------------------------------------------------------
function AgentModal({ agent, options, onClose }: { agent: Agent | null; options: ProviderOptions; onClose: () => void }) {
  const qc = useQueryClient();
  const toast = useToast();
  const [provider, setProvider] = useState('auto');
  const [model, setModel] = useState('');
  const [isEnabled, setIsEnabled] = useState(true);
  const [maxRetries, setMaxRetries] = useState('2');
  const [timeoutSeconds, setTimeoutSeconds] = useState('60');
  const [temperature, setTemperature] = useState('0.7');
  const [systemPrompt, setSystemPrompt] = useState('');
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!agent) return;
    setProvider(agent.provider || 'auto'); setModel(agent.model ?? ''); setIsEnabled(agent.isEnabled);
    setMaxRetries(String(agent.maxRetries)); setTimeoutSeconds(String(agent.timeoutSeconds));
    setTemperature(String(agent.temperature)); setSystemPrompt(agent.systemPrompt ?? '');
  }, [agent]);

  if (!agent) return null;
  const provOpts = optionsFor(agent, options);

  const save = async (e: FormEvent) => {
    e.preventDefault();
    const retries = Number(maxRetries); const timeout = Number(timeoutSeconds); const temp = Number(temperature);
    if (!Number.isInteger(retries) || retries < 0 || retries > 10) { toast.push('error', 'Tentativas devem ser um inteiro entre 0 e 10.'); return; }
    if (!Number.isInteger(timeout) || timeout < 5 || timeout > 3600) { toast.push('error', 'Tempo limite deve ser um inteiro entre 5 e 3600 segundos.'); return; }
    if (!Number.isFinite(temp) || temp < 0 || temp > 2) { toast.push('error', 'Temperatura deve estar entre 0 e 2.'); return; }
    setBusy(true);
    try {
      await api(`/agents/${agent.id}`, {
        method: 'PUT',
        body: { provider, model: model.trim(), isEnabled, maxRetries: retries, timeoutSeconds: timeout, temperature: temp, systemPrompt },
      });
      toast.push('success', `Agente "${agent.name}" atualizado.`);
      qc.invalidateQueries({ queryKey: ['agents'] });
      onClose();
    } catch (err) {
      toast.push('error', errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  return (
    <Modal
      open={!!agent}
      onClose={onClose}
      size="wide"
      title={<span className="flex items-center gap-8"><Bot size={16} className="text-green" /> {agent.name} <Badge tone="gray">{agent.typeLabel}</Badge></span>}
      footer={
        <>
          <button className="btn" onClick={onClose} type="button">Cancelar</button>
          <button className="btn btn-primary" type="submit" form="agent-form" disabled={busy}>{busy ? <span className="spinner" /> : <Play size={14} />} Salvar configuração</button>
        </>
      }
    >
      <form id="agent-form" onSubmit={save}>
        <p className="muted mb-12" style={{ fontSize: 13 }}>{agent.description}</p>
        <div className="form-grid">
          <Field label="Provedor" hint="'Automático' escolhe o primeiro provedor real configurado no ambiente. Provedor explícito sem credenciais falha com erro claro.">
            <select className="select" value={provider} onChange={(e) => setProvider(e.target.value)}>
              {provOpts.map((p) => <option key={p} value={p}>{PROVIDER_LABEL[p] ?? p}</option>)}
            </select>
          </Field>
          <Field label="Modelo" hint="Deixe em branco para usar o modelo padrão do provedor (variável de ambiente).">
            <input className="input" value={model} onChange={(e) => setModel(e.target.value)} maxLength={160} placeholder="(padrão do provedor)" />
          </Field>
          <Field label="Tentativas automáticas (0–10)">
            <input className="input" type="number" min={0} max={10} step={1} value={maxRetries} onChange={(e) => setMaxRetries(e.target.value)} />
          </Field>
          <Field label="Tempo limite em segundos (5–3600)">
            <input className="input" type="number" min={5} max={3600} step={1} value={timeoutSeconds} onChange={(e) => setTimeoutSeconds(e.target.value)} />
          </Field>
          <Field label="Temperatura (0–2)" hint="Valores menores geram respostas mais deterministas. Aplicável a agentes de texto.">
            <input className="input" type="number" min={0} max={2} step={0.05} value={temperature} onChange={(e) => setTemperature(e.target.value)} />
          </Field>
          <div className="flex items-end" style={{ paddingBottom: 7 }}>
            <Toggle checked={isEnabled} onChange={setIsEnabled} label={isEnabled ? 'Agente ativado' : 'Agente desativado — bloqueia a etapa'} />
          </div>
          <Field label="Prompt de sistema" className="span-2" hint="Instruções base do agente (opcional, máximo 8.000 caracteres). Use com cuidado: prompts alteram o comportamento editorial.">
            <textarea className="textarea" rows={8} value={systemPrompt} onChange={(e) => setSystemPrompt(e.target.value)} maxLength={8000} style={{ fontFamily: 'var(--mono)', fontSize: 12 }} />
          </Field>
        </div>
        <div className="divider" />
        <div className="flex gap-16 wrap muted" style={{ fontSize: 12 }}>
          <span><Clock size={12} /> Última execução: {agent.lastRunAt ? fmtDateTime(agent.lastRunAt) : 'nunca'}</span>
          <span>Execuções: {agent.stats.executions} ({agent.stats.succeeded} ok · {agent.stats.failed} falhas)</span>
          <span>Custo acumulado: {fmtUsd(agent.stats.totalCostUsd)}</span>
          {agent.configJson && agent.configJson !== '{}' && <span className="mono">config: {agent.configJson}</span>}
        </div>
      </form>
    </Modal>
  );
}
