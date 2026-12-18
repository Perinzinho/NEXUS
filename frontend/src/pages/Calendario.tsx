import { useEffect, useMemo, useState, type FormEvent } from 'react';
import { useNavigate } from 'react-router-dom';
import { useQuery, useQueryClient } from '@tanstack/react-query';
import {
  AlertTriangle, CalendarDays, CalendarClock, Check, ChevronLeft, ChevronRight, Clock, ExternalLink, Film, Pencil, Play,
  Plus, RefreshCw, Repeat, Trash2, Zap,
} from 'lucide-react';
import { api, errorMessage } from '../lib/api';
import { dateKey, fmtDateTime, fmtRelative, fmtTime } from '../lib/format';
import {
  Badge, DemoBadge, EmptyState, ErrorAlert, Field, LoadingBlock, Modal, PageHead, SectionCard, Tabs, Toggle, useToast,
  type Tone,
} from '../components/ui';

type Channel = { id: string; name: string; isActive: boolean };
type CalendarEvent = {
  type: string; at: string; title: string; isDemo: boolean; channelName: string | null; productionId: string | null;
  videoId: string | null; entityId: string | null; status: string; statusLabel: string; platformLabel: string | null; reference: string | null;
};
type Schedule = {
  id: string; kind: string; channelId: string; channelName: string | null; productionId: string | null; publicationId: string | null;
  name: string; recurrence: string; recurrenceLabel: string; timeOfDayMinutes: number; timeOfDay: string; dayOfWeek: number | null;
  timeZone: string; isDemo: boolean; isActive: boolean; nextRunAt: string | null; lastRunAt: string | null; createdAt: string; updatedAt: string;
};
type Options = {
  timeZones: string[]; recurrences: { value: string; label: string }[]; kinds: { value: string; label: string }[]; weekDays: string[];
};

const EVENT_META: Record<string, { label: string; tone: Tone; icon: typeof Film; cls: string; dot: string }> = {
  schedule: { label: 'Agenda', tone: 'violet', icon: Repeat, cls: 'schedule', dot: 'amber' },
  productionScheduled: { label: 'Produção agendada', tone: 'blue', icon: CalendarClock, cls: '', dot: 'blue' },
  productionPublished: { label: 'Produção publicada', tone: 'green', icon: Film, cls: 'published', dot: 'green' },
  publicationScheduled: { label: 'Publicação agendada', tone: 'amber', icon: Clock, cls: 'publication', dot: 'violet' },
  publicationPublished: { label: 'Publicação publicada', tone: 'green', icon: Zap, cls: 'publication published', dot: 'green' },
};

const WEEK_HEAD = ['dom', 'seg', 'ter', 'qua', 'qui', 'sex', 'sáb'];

function monthRange(cursor: Date) {
  const first = new Date(cursor.getFullYear(), cursor.getMonth(), 1);
  const gridStart = new Date(first);
  gridStart.setDate(1 - first.getDay());
  const last = new Date(cursor.getFullYear(), cursor.getMonth() + 1, 0);
  const gridEnd = new Date(last);
  gridEnd.setDate(last.getDate() + (6 - last.getDay()));
  gridEnd.setHours(23, 59, 59, 999);
  return { first, last, gridStart, gridEnd };
}

function buildDays(start: Date, end: Date): Date[] {
  const out: Date[] = [];
  const cur = new Date(start.getFullYear(), start.getMonth(), start.getDate());
  const stop = new Date(end.getFullYear(), end.getMonth(), end.getDate());
  while (cur <= stop && out.length < 42) {
    out.push(new Date(cur));
    cur.setDate(cur.getDate() + 1);
  }
  return out;
}

export default function Calendario() {
  const qc = useQueryClient();
  const toast = useToast();
  const [tab, setTab] = useState<'calendar' | 'schedules'>('calendar');
  const [cursor, setCursor] = useState(() => new Date());
  const [channelId, setChannelId] = useState('');
  const [editSchedule, setEditSchedule] = useState<Schedule | 'new' | null>(null);
  const [selectedDay, setSelectedDay] = useState<string | null>(null);
  const [detailEvent, setDetailEvent] = useState<CalendarEvent | null>(null);
  const [busyId, setBusyId] = useState<string | null>(null);
  const navigate = useNavigate();

  const channels = useQuery({ queryKey: ['channels'], queryFn: () => api<{ items: Channel[] }>('/channels') });
  const options = useQuery({ queryKey: ['schedule-options'], queryFn: () => api<Options>('/schedules/options') });
  const schedules = useQuery({ queryKey: ['schedules'], queryFn: () => api<{ items: Schedule[] }>('/schedules') });

  const range = useMemo(() => monthRange(cursor), [cursor]);
  const calendar = useQuery({
    queryKey: ['calendar', range.gridStart.toISOString(), range.gridEnd.toISOString(), channelId],
    queryFn: () => api<{ from: string; to: string; now: string; events: CalendarEvent[] }>(
      `/schedules/calendar?start=${encodeURIComponent(range.gridStart.toISOString())}&end=${encodeURIComponent(range.gridEnd.toISOString())}${channelId ? `&channelId=${channelId}` : ''}`,
    ),
  });

  const days = useMemo(() => buildDays(range.gridStart, range.gridEnd), [range]);
  const eventsByDay = useMemo(() => {
    const map = new Map<string, CalendarEvent[]>();
    for (const ev of calendar.data?.events ?? []) {
      const k = dateKey(new Date(ev.at));
      const arr = map.get(k) ?? [];
      arr.push(ev);
      map.set(k, arr);
    }
    return map;
  }, [calendar.data]);

  useEffect(() => { setSelectedDay(null); }, [cursor.getTime(), channelId]);

  const events = calendar.data?.events ?? [];
  const todayKey = dateKey(new Date());
  const upcoming = useMemo(() => {
    const now = Date.now();
    return events.filter((e) => new Date(e.at).getTime() >= now - 60_000).slice(0, 8);
  }, [events]);

  const scheduleList = schedules.data?.items ?? [];
  const selectedEvents = selectedDay ? (eventsByDay.get(selectedDay) ?? []) : [];

  const refresh = () => {
    qc.invalidateQueries({ queryKey: ['calendar'] });
    qc.invalidateQueries({ queryKey: ['schedules'] });
  };

  const scheduleAction = async (key: string, fn: () => Promise<any>) => {
    setBusyId(key);
    try {
      const res = await fn();
      toast.push('success', res?.message || 'Agenda atualizada.');
      refresh();
      return res;
    } catch (err) {
      toast.push('error', errorMessage(err));
      return null;
    } finally {
      setBusyId(null);
    }
  };

  const openEvent = (ev: CalendarEvent) => {
    if (ev.type === 'publicationScheduled' || ev.type === 'publicationPublished') { setDetailEvent(ev); return; }
    if (ev.productionId) { navigate(`/producao/${ev.productionId}`); return; }
    setDetailEvent(ev);
  };

  const monthLabel = new Intl.DateTimeFormat('pt-BR', { month: 'long', year: 'numeric' }).format(cursor);

  return (
    <>
      <PageHead
        title="Calendário de publicações"
        desc="Agendas recorrentes de produção, produções programadas, publicações agendadas e o histórico do que já foi publicado. Horários exibidos no seu fuso local."
        actions={
          <>
            <button className="btn" onClick={refresh} disabled={calendar.isFetching}><RefreshCw size={14} className={calendar.isFetching ? 'spin' : ''} /> Atualizar</button>
            <button className="btn btn-primary" onClick={() => setEditSchedule('new')}><Plus size={14} /> Nova agenda</button>
          </>
        }
      />

      <div className="card mb-16">
        <div style={{ padding: '8px 16px 0' }}>
          <Tabs
            active={tab}
            onChange={(t) => setTab(t as 'calendar' | 'schedules')}
            tabs={[
              { id: 'calendar', label: <><CalendarDays size={14} /> Calendário</> },
              { id: 'schedules', label: <><Repeat size={14} /> Agendas</>, count: scheduleList.length },
            ]}
          />
        </div>

        {tab === 'calendar' ? (
          <div className="card-body">
            {calendar.isError && <ErrorAlert error={calendar.error} onRetry={() => calendar.refetch()} />}
            {!calendar.isError && (
              <>
                <div className="flex items-center gap-10 wrap mb-12">
                  <div className="flex items-center gap-6">
                    <button className="btn btn-sm btn-icon" title="Mês anterior" onClick={() => setCursor(new Date(cursor.getFullYear(), cursor.getMonth() - 1, 1))}><ChevronLeft size={15} /></button>
                    <button className="btn btn-sm" onClick={() => setCursor(new Date())}>Hoje</button>
                    <button className="btn btn-sm btn-icon" title="Próximo mês" onClick={() => setCursor(new Date(cursor.getFullYear(), cursor.getMonth() + 1, 1))}><ChevronRight size={15} /></button>
                  </div>
                  <div style={{ fontWeight: 800, fontSize: 17, textTransform: 'capitalize' }}>{monthLabel}</div>
                  <div className="grow" />
                  <select className="select select-sm" style={{ width: 220 }} value={channelId} onChange={(e) => setChannelId(e.target.value)} aria-label="Filtrar por canal">
                    <option value="">Todos os canais</option>
                    {(channels.data?.items ?? []).map((c) => <option key={c.id} value={c.id}>{c.name}</option>)}
                  </select>
                </div>

                <div className="flex gap-10 wrap mb-12" style={{ fontSize: 11.5 }}>
                  <span className="flex items-center gap-6 muted"><span className="dot amber" /> Agenda</span>
                  <span className="flex items-center gap-6 muted"><span className="dot" style={{ background: 'var(--blue)' }} /> Produção agendada</span>
                  <span className="flex items-center gap-6 muted"><span className="dot green" /> Produção / publicação concluída</span>
                  <span className="flex items-center gap-6 muted"><span className="dot" style={{ background: 'var(--violet)' }} /> Publicação agendada</span>
                  <span className="flex items-center gap-6 muted">borda tracejada = [DEMO]</span>
                </div>

                {calendar.isLoading ? <LoadingBlock label="Carregando calendário…" /> : (
                  <div className="cal-scroll">
                    <div className="cal-grid">
                      {WEEK_HEAD.map((d) => <div key={d} className="cal-dow">{d}</div>)}
                      {days.map((d) => {
                        const k = dateKey(d);
                        const inMonth = d.getMonth() === cursor.getMonth();
                        const isToday = k === todayKey;
                        const dayEvents = eventsByDay.get(k) ?? [];
                        return (
                          <div
                            key={k}
                            className={`cal-cell ${inMonth ? '' : 'other'} ${isToday ? 'today' : ''}`}
                            style={selectedDay === k ? { boxShadow: 'inset 0 0 0 1px var(--green-line)', background: 'rgba(45, 245, 152, 0.045)' } : undefined}
                            onClick={() => setSelectedDay(dayEvents.length > 0 ? k : null)}
                            title={dayEvents.length > 0 ? 'Clique para ver todos os eventos do dia' : undefined}
                          >
                            <div className="cal-day"><span>{d.getDate()}</span>{isToday && <span>hoje</span>}</div>
                            {dayEvents.slice(0, 3).map((ev, i) => {
                              const meta = EVENT_META[ev.type] ?? { label: ev.type, tone: 'gray' as Tone, icon: Clock, cls: '', dot: '' };
                              return (
                                <button
                                  type="button"
                                  key={`${ev.type}-${ev.entityId ?? i}-${i}`}
                                  className={`cal-event ${meta.cls} ${ev.isDemo ? 'demo' : ''}`}
                                  title={`${fmtTime(ev.at)} · ${ev.title}${ev.isDemo ? ' [DEMO]' : ''}`}
                                  onClick={(e) => { e.stopPropagation(); openEvent(ev); }}
                                >
                                  <span className="mono">{fmtTime(ev.at)}</span> {ev.isDemo ? '[DEMO] ' : ''}{ev.title}
                                </button>
                              );
                            })}
                            {dayEvents.length > 3 && <span className="code-line" style={{ fontSize: 10.5 }}>+{dayEvents.length - 3} evento(s)</span>}
                          </div>
                        );
                      })}
                    </div>
                  </div>
                )}

                <div className="grid mt-16" style={{ gridTemplateColumns: 'minmax(0, 1fr) minmax(0, 1fr)', gap: 16 }}>
                  <div>
                    <div className="field-label mb-8 flex items-center gap-6"><Clock size={13} /> {selectedDay ? `Eventos de ${selectedDay.split('-').reverse().join('/')}` : 'Próximos eventos do mês'}</div>
                    {(selectedDay ? selectedEvents : upcoming).length === 0 ? (
                      <div className="muted" style={{ fontSize: 12.5 }}>Nenhum evento {selectedDay ? 'neste dia' : 'futuro neste mês'} para o filtro selecionado.</div>
                    ) : (
                      <div className="flex flex-col gap-6">
                        {(selectedDay ? selectedEvents : upcoming).map((ev, i) => {
                          const meta = EVENT_META[ev.type] ?? { label: ev.type, tone: 'gray' as Tone, icon: Clock };
                          const Icon = meta.icon;
                          return (
                            <button type="button" key={`${ev.type}-${ev.entityId ?? i}`} className="reco" style={{ textAlign: 'left', cursor: 'pointer', padding: '8px 10px', gap: 6 }} onClick={() => openEvent(ev)}>
                              <div className="flex items-center gap-8 wrap">
                                <Icon size={13} className={`text-${meta.tone === 'gray' ? 'green' : meta.tone}`} />
                                <strong style={{ fontSize: 12.5 }}>{ev.title}</strong>
                                {ev.isDemo && <DemoBadge small />}
                                <div className="grow" />
                                <span className="mono dim" style={{ fontSize: 11.5 }}>{fmtDateTime(ev.at)}</span>
                              </div>
                              <div className="flex items-center gap-6 wrap" style={{ fontSize: 11.5 }}>
                                <Badge tone={meta.tone}>{meta.label}</Badge>
                                <span className="muted">{ev.channelName || 'sem canal'}{ev.platformLabel ? ` · ${ev.platformLabel}` : ''} · {ev.statusLabel}</span>
                              </div>
                            </button>
                          );
                        })}
                      </div>
                    )}
                  </div>
                  <div>
                    <div className="field-label mb-8 flex items-center gap-6"><Repeat size={13} /> Agendas ativas</div>
                    {scheduleList.filter((s) => s.isActive).length === 0 ? (
                      <div className="muted" style={{ fontSize: 12.5 }}>Nenhuma agenda ativa. Crie uma em “Nova agenda” para o Scheduler Worker produzir automaticamente nos horários definidos.</div>
                    ) : (
                      <div className="flex flex-col gap-6">
                        {scheduleList.filter((s) => s.isActive).sort((a, b) => (a.nextRunAt ?? '').localeCompare(b.nextRunAt ?? '')).slice(0, 6).map((s) => (
                          <div key={s.id} className="flex items-center gap-8" style={{ padding: '7px 10px', border: '1px solid var(--line)', borderRadius: 9, background: 'var(--panel-2)' }}>
                            <Repeat size={13} className="text-violet" />
                            <div className="grow" style={{ minWidth: 0 }}>
                              <div style={{ fontWeight: 600, fontSize: 12.5 }} className="truncate">{s.name} {s.isDemo && <DemoBadge small />}</div>
                              <div className="cell-sub" style={{ marginTop: 0 }}>{s.channelName || 'canal'} · {s.recurrenceLabel} às {s.timeOfDay} ({s.timeZone})</div>
                            </div>
                            <div className="right nowrap"><div className="mono" style={{ fontSize: 11.5 }}>{s.nextRunAt ? fmtDateTime(s.nextRunAt) : '—'}</div><div className="cell-sub" style={{ marginTop: 0 }}>{s.nextRunAt ? fmtRelative(s.nextRunAt) : ''}</div></div>
                          </div>
                        ))}
                      </div>
                    )}
                  </div>
                </div>
              </>
            )}
          </div>
        ) : (
          <div className="card-body">
            {schedules.isLoading ? <LoadingBlock label="Carregando agendas…" /> : schedules.isError ? <ErrorAlert error={schedules.error} onRetry={() => schedules.refetch()} /> : scheduleList.length === 0 ? (
              <EmptyState icon={<Repeat size={30} />} title="Nenhuma agenda cadastrada">
                Agendas permitem que o NEXUS inicie produções automaticamente em horários definidos (diária, semanal ou única). Clique em <strong>Nova agenda</strong> para criar.
              </EmptyState>
            ) : (
              <div className="table-wrap" style={{ border: '1px solid var(--line)', borderRadius: 10 }}>
                <table className="tbl">
                  <thead>
                    <tr><th>Nome</th><th>Canal</th><th>Recorrência</th><th>Horário</th><th>Origem</th><th>Status</th><th>Próxima execução</th><th>Última execução</th><th className="right">Ações</th></tr>
                  </thead>
                  <tbody>
                    {scheduleList.map((s) => (
                      <tr key={s.id}>
                        <td><div className="cell-main">{s.name} {s.isDemo && <DemoBadge small />}</div><div className="cell-sub">produção de vídeo · criada {fmtDateTime(s.createdAt)}</div></td>
                        <td>{s.channelName || '—'}</td>
                        <td><Badge tone="violet"><Repeat size={11} /> {s.recurrenceLabel}</Badge>{s.recurrence === 'Weekly' && s.dayOfWeek !== null && <div className="cell-sub">{(options.data?.weekDays ?? ['dom', 'seg', 'ter', 'qua', 'qui', 'sex', 'sáb'])[s.dayOfWeek] ?? `dia ${s.dayOfWeek}`}</div>}</td>
                        <td><span className="mono" style={{ fontWeight: 700 }}>{s.timeOfDay}</span><div className="cell-sub">{s.timeZone}</div></td>
                        <td>{s.isDemo ? <Badge tone="amber">DEMO</Badge> : <Badge tone="green">real</Badge>}</td>
                        <td>{s.isActive ? <Badge tone="green">ativa</Badge> : <Badge tone="gray">inativa</Badge>}</td>
                        <td className="nowrap">{s.nextRunAt ? <><span className="mono" style={{ fontSize: 12 }}>{fmtDateTime(s.nextRunAt)}</span><div className="cell-sub">{fmtRelative(s.nextRunAt)}</div></> : <span className="dim">—</span>}</td>
                        <td className="nowrap muted" style={{ fontSize: 12 }}>{s.lastRunAt ? fmtDateTime(s.lastRunAt) : <span className="dim">nunca executada</span>}</td>
                        <td className="right nowrap">
                          <button className="btn btn-sm btn-ghost btn-icon" title={s.isActive ? 'Desativar agenda' : 'Ativar agenda'} disabled={busyId !== null} onClick={() => scheduleAction(`toggle-${s.id}`, () => api(`/schedules/${s.id}/toggle`, { method: 'POST' }))}>
                            {s.isActive ? <Check size={13} className="text-green" /> : <Play size={13} />}
                          </button>
                          <button className="btn btn-sm btn-ghost btn-icon" title="Executar agora (cria uma produção)" disabled={busyId !== null || !s.isActive} onClick={() => {
                            if (!window.confirm(`Executar a agenda "${s.name}" agora? Será criada uma produção ${s.isDemo ? '[DEMO] ' : ''}e enfileirada para o worker.`)) return;
                            scheduleAction(`run-${s.id}`, () => api(`/schedules/${s.id}/run-now`, { method: 'POST' }));
                          }}><Zap size={13} className="text-amber" /></button>
                          <button className="btn btn-sm btn-ghost btn-icon" title="Editar agenda" onClick={() => setEditSchedule(s)}><Pencil size={13} /></button>
                          <button className="btn btn-sm btn-ghost btn-icon" title="Excluir agenda" disabled={busyId !== null} onClick={() => {
                            if (!window.confirm(`Excluir a agenda "${s.name}"? Produções já criadas por ela não são afetadas.`)) return;
                            scheduleAction(`del-${s.id}`, () => api(`/schedules/${s.id}`, { method: 'DELETE' }));
                          }}><Trash2 size={13} /></button>
                        </td>
                      </tr>
                    ))}
                  </tbody>
                </table>
              </div>
            )}
            <div className="alert alert-info mt-12" style={{ fontSize: 12.5 }}>
              <AlertTriangle size={15} />
              <div>
                O <strong>Scheduler Worker</strong> verifica as agendas ativas a cada minuto e cria a produção quando chega o horário (respeitando pausa global, limites de orçamento e status do canal). Agendas <strong>DEMO</strong> usam os provedores simulados locais, com custo real zero. Para publicar em um horário específico, use a ação <strong>Agendar</strong> em uma publicação pendente na <a href="/fila">Fila de vídeos</a>.
              </div>
            </div>
          </div>
        )}
      </div>

      {/* Detalhe do dia (lista completa) */}
      <Modal open={!!selectedDay && selectedEvents.length > 0} onClose={() => setSelectedDay(null)} title={selectedDay ? `Eventos de ${selectedDay.split('-').reverse().join('/')}` : ''}>
        <div className="flex flex-col gap-8">
          {selectedEvents.map((ev, i) => {
            const meta = EVENT_META[ev.type] ?? { label: ev.type, tone: 'gray' as Tone, icon: Clock };
            const Icon = meta.icon;
            return (
              <button type="button" key={i} className="reco" style={{ textAlign: 'left', cursor: 'pointer', padding: '10px 12px' }} onClick={() => { setSelectedDay(null); openEvent(ev); }}>
                <div className="flex items-center gap-8 wrap">
                  <Icon size={14} className="text-green" /><strong>{ev.title}</strong> {ev.isDemo && <DemoBadge small />}
                  <div className="grow" /><span className="mono dim">{fmtTime(ev.at)}</span>
                </div>
                <div className="muted" style={{ fontSize: 12 }}>{meta.label} · {ev.channelName || 'sem canal'}{ev.platformLabel ? ` · ${ev.platformLabel}` : ''} · {ev.statusLabel}{ev.reference ? ` · ${ev.reference}` : ''}</div>
              </button>
            );
          })}
        </div>
      </Modal>

      {/* Detalhe de publicação/agenda */}
      <Modal
        open={!!detailEvent}
        onClose={() => setDetailEvent(null)}
        title={detailEvent ? `${EVENT_META[detailEvent.type]?.label ?? 'Evento'}${detailEvent.isDemo ? ' [DEMO]' : ''}` : ''}
        footer={
          detailEvent ? (
            <>
              <button className="btn" onClick={() => setDetailEvent(null)}>Fechar</button>
              {detailEvent.productionId && <button className="btn btn-primary" onClick={() => { const p = detailEvent.productionId; setDetailEvent(null); navigate(`/producao/${p}`); }}><ExternalLink size={14} /> Abrir produção</button>}
            </>
          ) : undefined
        }
      >
        {detailEvent && (
          <dl className="kv">
            <dt>Título</dt><dd>{detailEvent.title}</dd>
            <dt>Quando</dt><dd>{fmtDateTime(detailEvent.at)} <span className="dim">({fmtRelative(detailEvent.at)})</span></dd>
            <dt>Canal</dt><dd>{detailEvent.channelName || '—'}</dd>
            {detailEvent.platformLabel && <><dt>Plataforma</dt><dd>{detailEvent.platformLabel}</dd></>}
            <dt>Status</dt><dd>{detailEvent.statusLabel}</dd>
            {detailEvent.productionId && <><dt>Produção</dt><dd className="mono" style={{ fontSize: 11.5 }}>{detailEvent.reference || detailEvent.productionId}</dd></>}
            {detailEvent.type === 'schedule' && (
              <>
                <dt>Agenda</dt><dd>Recorrência programada — o Scheduler Worker criará a produção no horário.</dd>
              </>
            )}
            {(detailEvent.type === 'publicationScheduled' || detailEvent.type === 'publicationPublished') && (
              <><dt>Detalhes</dt><dd>Acompanhe e gerencie esta publicação na <a href="/fila">Fila de vídeos</a> (aba Publicações).</dd></>
            )}
          </dl>
        )}
      </Modal>

      <ScheduleModal
        schedule={editSchedule}
        channels={channels.data?.items ?? []}
        options={options.data}
        onClose={() => setEditSchedule(null)}
        onSaved={(msg) => { toast.push('success', msg); refresh(); }}
        onError={(msg) => toast.push('error', msg)}
      />
    </>
  );
}

// ---------------------------------------------------------------------------------------
function ScheduleModal({ schedule, channels, options, onClose, onSaved, onError }: {
  schedule: Schedule | 'new' | null; channels: Channel[]; options: Options | undefined;
  onClose: () => void; onSaved: (msg: string) => void; onError: (msg: string) => void;
}) {
  const isNew = schedule === 'new';
  const existing = schedule && schedule !== 'new' ? schedule : null;
  const [name, setName] = useState('');
  const [channelId, setChannelId] = useState('');
  const [recurrence, setRecurrence] = useState('Daily');
  const [time, setTime] = useState('09:00');
  const [dayOfWeek, setDayOfWeek] = useState('1');
  const [timeZone, setTimeZone] = useState('America/Sao_Paulo');
  const [isDemo, setIsDemo] = useState(true);
  const [isActive, setIsActive] = useState(true);
  const [busy, setBusy] = useState(false);

  useEffect(() => {
    if (!schedule) return;
    if (schedule === 'new') {
      setName(''); setChannelId(channels.find((c) => c.isActive)?.id ?? channels[0]?.id ?? ''); setRecurrence('Daily');
      setTime('09:00'); setDayOfWeek('1'); setTimeZone('America/Sao_Paulo'); setIsDemo(true); setIsActive(true);
    } else {
      setName(schedule.name); setChannelId(schedule.channelId); setRecurrence(schedule.recurrence);
      setTime(schedule.timeOfDay); setDayOfWeek(String(schedule.dayOfWeek ?? 1)); setTimeZone(schedule.timeZone);
      setIsDemo(schedule.isDemo); setIsActive(schedule.isActive);
    }
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [schedule]);

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    if (name.trim().length < 2) { onError('Informe um nome para a agenda.'); return; }
    if (!channelId) { onError('Selecione o canal.'); return; }
    const m = /^(\d{1,2}):(\d{2})$/.exec(time.trim());
    if (!m || Number(m[1]) > 23 || Number(m[2]) > 59) { onError('Informe um horário válido (HH:MM).'); return; }
    const minutes = Number(m[1]) * 60 + Number(m[2]);
    const body = {
      kind: 'Production', channelId, name: name.trim(), recurrence, timeOfDayMinutes: minutes,
      dayOfWeek: recurrence === 'Weekly' ? Number(dayOfWeek) : null,
      timeZone, isDemo, isActive,
    };
    setBusy(true);
    try {
      if (isNew) await api('/schedules', { method: 'POST', body });
      else await api(`/schedules/${existing!.id}`, { method: 'PUT', body });
      onSaved(isNew ? 'Agenda criada.' : 'Agenda atualizada.');
      onClose();
    } catch (err) {
      onError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  const zones = Array.from(new Set([...(options?.timeZones ?? []), timeZone].filter(Boolean)));
  const weekDays = options?.weekDays ?? ['Domingo', 'Segunda-feira', 'Terça-feira', 'Quarta-feira', 'Quinta-feira', 'Sexta-feira', 'Sábado'];
  const recurrences = options?.recurrences ?? [{ value: 'Once', label: 'Uma vez' }, { value: 'Daily', label: 'Diariamente' }, { value: 'Weekly', label: 'Semanalmente' }];

  return (
    <Modal
      open={!!schedule}
      onClose={onClose}
      title={isNew ? <span className="flex items-center gap-8"><Plus size={16} className="text-green" /> Nova agenda de produção</span> : <span className="flex items-center gap-8"><Pencil size={15} className="text-green" /> Editar agenda · {existing?.name}</span>}
      footer={
        <>
          <button className="btn" type="button" onClick={onClose}>Cancelar</button>
          <button className="btn btn-primary" type="submit" form="schedule-form" disabled={busy}>{busy ? <span className="spinner" /> : <Check size={14} />} {isNew ? 'Criar agenda' : 'Salvar alterações'}</button>
        </>
      }
    >
      <form id="schedule-form" onSubmit={submit} className="form-grid">
        <Field label="Nome da agenda *" className="span-2">
          <input className="input" value={name} onChange={(e) => setName(e.target.value)} maxLength={200} required autoFocus placeholder="Ex.: Shorts diário de mistérios" />
        </Field>
        <Field label="Canal *">
          <select className="select" value={channelId} onChange={(e) => setChannelId(e.target.value)} required>
            <option value="">Selecione…</option>
            {channels.map((c) => <option key={c.id} value={c.id}>{c.name}{c.isActive ? '' : ' (inativo)'}</option>)}
          </select>
        </Field>
        <Field label="Recorrência">
          <select className="select" value={recurrence} onChange={(e) => setRecurrence(e.target.value)}>
            {recurrences.map((r) => <option key={r.value} value={r.value}>{r.label}</option>)}
          </select>
        </Field>
        <Field label="Horário (HH:MM) *" hint="Interpretado no fuso horário selecionado.">
          <input className="input mono" type="time" value={time} onChange={(e) => setTime(e.target.value)} required />
        </Field>
        {recurrence === 'Weekly' ? (
          <Field label="Dia da semana">
            <select className="select" value={dayOfWeek} onChange={(e) => setDayOfWeek(e.target.value)}>
              {weekDays.map((d, i) => <option key={d} value={String(i)}>{d}</option>)}
            </select>
          </Field>
        ) : (
          <div />
        )}
        <Field label="Fuso horário" hint="Identificador IANA.">
          <select className="select" value={timeZone} onChange={(e) => setTimeZone(e.target.value)}>
            {zones.map((z) => <option key={z} value={z}>{z}</option>)}
          </select>
        </Field>
        <div className="flex flex-col gap-8" style={{ paddingTop: 20 }}>
          <Toggle checked={isDemo} onChange={setIsDemo} label={isDemo ? 'Produção DEMO (simulada, custo real zero)' : 'Produção real (usa provedores configurados e orçamento)'} />
          <Toggle checked={isActive} onChange={setIsActive} label={isActive ? 'Agenda ativa' : 'Agenda inativa'} />
        </div>
        {!isDemo && (
          <div className="alert alert-warn span-2" style={{ fontSize: 12 }}>
            <AlertTriangle size={14} />
            <div>Agendas reais só disparam se o orçamento e os provedores estiverem configurados, a automação não estiver pausada e o canal estiver ativo. Caso contrário, a execução falha com log e é ignorada com segurança.</div>
          </div>
        )}
      </form>
    </Modal>
  );
}
