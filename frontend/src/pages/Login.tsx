import { useState, type FormEvent } from 'react';
import { Navigate, useLocation, useNavigate } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import { ArrowRight, BrainCircuit, CheckCircle2, CircleAlert, Database, KeyRound, Lock, Mail, ShieldCheck, Sparkles } from 'lucide-react';
import { api, errorMessage } from '../lib/api';
import { useAuth } from '../lib/auth';
import { Spinner } from '../components/ui';

type ConfigStatus = {
  environment: string;
  status: {
    databaseConfigured: boolean; databaseDescription: string; ffmpegAvailable: boolean; ffmpegVersion: string;
    workersEnabled: boolean; demoModeSetting: boolean;
    groups: { key: string; name: string; selected: string; providers: { name: string; isConfigured: boolean; isDemo?: boolean }[]; missingAny: string[] }[];
    publishers: { platform: string; name: string; configured: boolean }[];
    integrations: { key: string; name: string; category: string; isConfigured: boolean; detail: string | null }[];
  };
};

const FLOW = ['Pauta', 'Pesquisa', 'Roteiro', 'Storyboard', 'Narração', 'Imagens', 'Renderização', 'QC', 'Publicação', 'Analytics'];

export default function Login() {
  const { user, login } = useAuth();
  const navigate = useNavigate();
  const location = useLocation() as { state?: { from?: string } };
  const [email, setEmail] = useState('');
  const [password, setPassword] = useState('');
  const [error, setError] = useState<string | null>(null);
  const [busy, setBusy] = useState(false);

  const cfg = useQuery({
    queryKey: ['config-status-public'],
    queryFn: () => api<ConfigStatus>('/config/status', { auth: false }),
    staleTime: 60000,
    retry: 1,
  });

  if (user) return <Navigate to={location.state?.from || '/'} replace />;

  const submit = async (e: FormEvent) => {
    e.preventDefault();
    setError(null);
    setBusy(true);
    try {
      await login(email.trim(), password);
      navigate(location.state?.from || '/', { replace: true });
    } catch (err) {
      setError(errorMessage(err));
    } finally {
      setBusy(false);
    }
  };

  const st = cfg.data?.status;

  return (
    <div className="login-wrap">
      <section className="login-hero">
        <div>
          <div className="brand" style={{ padding: 0 }}>
            <div className="brand-mark"><Sparkles size={20} /></div>
            <div>
              <div className="brand-name">NEXUS</div>
              <div className="brand-sub">Fábrica de vídeos curtos com IA</div>
            </div>
          </div>
          <h1 className="login-headline">Da pauta ao vídeo publicado,<br /><span>operado por agentes de IA.</span></h1>
          <p className="login-lead">
            Pesquisa com fontes verificáveis, roteiro, storyboard, narração, imagens originais, renderização com FFmpeg,
            controle de qualidade, publicação e analytics — tudo em um único painel, com custos e limites sob controle.
          </p>
          <div className="login-flow">
            {FLOW.map((step, i) => (
              <span className="flow-step" key={step}><i>{String(i + 1).padStart(2, '0')}</i>{step}</span>
            ))}
          </div>
        </div>

        <div className="grid grid-2" style={{ maxWidth: 640, gap: 10 }}>
          {[
            { icon: <BrainCircuit size={15} />, title: 'Provedores plugáveis', text: 'OpenAI, Anthropic, Ollama, ElevenLabs, Stability, Tavily, Brave e Wikipédia via variáveis de ambiente.' },
            { icon: <ShieldCheck size={15} />, title: 'Segurança e limites', text: 'Orçamento diário/mensal, pausa automática por falhas, QC obrigatório antes de publicar e deduplicação.' },
            { icon: <Database size={15} />, title: 'Neon PostgreSQL', text: 'Banco único com migrações, auditoria, histórico de versões e tentativas de publicação.' },
            { icon: <CheckCircle2 size={15} />, title: 'Modo demonstração', text: 'Fluxo completo com arquivos locais, marcado como [DEMO], custo real zero e sem métricas inventadas.' },
          ].map((f) => (
            <div key={f.title} className="card card-pad" style={{ padding: '13px 14px', background: 'rgba(9, 17, 15, 0.72)' }}>
              <div className="flex items-center gap-8" style={{ color: 'var(--green)', fontWeight: 700, fontSize: 12.5 }}>{f.icon}{f.title}</div>
              <div className="muted mt-4" style={{ fontSize: 12 }}>{f.text}</div>
            </div>
          ))}
        </div>

        <div className="login-checks">
          {st ? (
            <>
              <div className="flex items-center gap-8"><span className={`dot ${st.databaseConfigured ? 'green' : 'red'}`} /> Banco: {st.databaseDescription || 'não configurado'}</div>
              <div className="flex items-center gap-8"><span className={`dot ${st.ffmpegAvailable ? 'green' : 'amber'}`} /> FFmpeg {st.ffmpegAvailable ? 'disponível' : 'ausente (obrigatório para renderizar)'} · Workers {st.workersEnabled ? 'ativos' : 'desligados'}</div>
              <div className="flex items-center gap-8">
                <span className={`dot ${st.groups.filter((g) => g.providers.some((p) => p.isConfigured)).length > 0 ? 'green' : 'amber'}`} />
                Provedores reais de IA configurados: {st.groups.filter((g) => g.providers.some((p) => p.isConfigured)).map((g) => g.name).join(', ') || 'nenhum — apenas modo [DEMO]'}
              </div>
            </>
          ) : cfg.isError ? (
            <div className="flex items-center gap-8 text-amber"><CircleAlert size={13} /> Não foi possível consultar o status da API ({errorMessage(cfg.error)}).</div>
          ) : (
            <div className="flex items-center gap-8"><Spinner /> Verificando integrações…</div>
          )}
        </div>
      </section>

      <section className="login-form-side">
        <form className="login-card" onSubmit={submit}>
          <div className="brand-mark" style={{ width: 46, height: 46, borderRadius: 13, marginBottom: 18 }}><Lock size={20} /></div>
          <h2>Acesso administrativo</h2>
          <p className="muted mt-8">Entre com as credenciais do administrador definidas nas variáveis <span className="mono">ADMIN_EMAIL</span> e <span className="mono">ADMIN_PASSWORD</span>.</p>

          <div className="flex flex-col gap-12 mt-24">
            <label className="field">
              <span className="field-label">E-mail</span>
              <div style={{ position: 'relative' }}>
                <Mail size={15} style={{ position: 'absolute', left: 11, top: 10.5, color: 'var(--dim)' }} />
                <input className="input" style={{ paddingLeft: 34 }} type="email" autoComplete="username" placeholder="admin@nexus.local" value={email} onChange={(e) => setEmail(e.target.value)} required autoFocus />
              </div>
            </label>
            <label className="field">
              <span className="field-label">Senha</span>
              <div style={{ position: 'relative' }}>
                <KeyRound size={15} style={{ position: 'absolute', left: 11, top: 10.5, color: 'var(--dim)' }} />
                <input className="input" style={{ paddingLeft: 34 }} type="password" autoComplete="current-password" placeholder="••••••••••••" value={password} onChange={(e) => setPassword(e.target.value)} required minLength={1} />
              </div>
            </label>
            {error && (
              <div className="alert alert-error" role="alert"><CircleAlert size={16} /><div>{error}</div></div>
            )}
            <button className="btn btn-primary btn-lg btn-block" type="submit" disabled={busy}>
              {busy ? <Spinner /> : <Lock size={15} />} {busy ? 'Entrando…' : 'Entrar no painel'} {!busy && <ArrowRight size={15} />}
            </button>
          </div>

          <div className="login-hint">
            <strong className="text-green">Primeiro acesso?</strong> O administrador inicial é criado automaticamente na primeira inicialização a partir de <span className="mono">ADMIN_EMAIL</span> / <span className="mono">ADMIN_PASSWORD</span> (veja o arquivo <span className="mono">.env.local</span> gerado no setup). A senha pode ser trocada em Configurações.
          </div>
          {cfg.data && (
            <div className="mt-16 dim" style={{ fontSize: 11.5, fontFamily: 'var(--mono)' }}>
              ambiente: {cfg.data.environment} · modo demo: {cfg.data.status.demoModeSetting ? 'habilitado' : 'desabilitado'}
            </div>
          )}
        </form>
      </section>
    </div>
  );
}
