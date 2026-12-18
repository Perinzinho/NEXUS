import { useEffect, useState } from 'react';
import { NavLink, Outlet, useLocation } from 'react-router-dom';
import { useQuery } from '@tanstack/react-query';
import {
  Activity, BarChart3, Bot, CalendarDays, Clapperboard, Database, FileText, Film, LayoutDashboard,
  ListVideo, LogOut, Menu, PanelsTopLeft, PauseCircle, Search, Settings, Share2, Sparkles, Wallet, X,
} from 'lucide-react';
import { api } from '../lib/api';
import { useAuth } from '../lib/auth';
import { initials } from '../lib/format';
import { Spinner } from './ui';

type NavItem = { to: string; label: string; icon: typeof LayoutDashboard; end?: boolean };
type NavGroup = { title: string; items: NavItem[] };

export const NAV_GROUPS: NavGroup[] = [
  {
    title: 'Visão geral',
    items: [{ to: '/', label: 'Dashboard', icon: LayoutDashboard, end: true }],
  },
  {
    title: 'Produção',
    items: [
      { to: '/producao', label: 'Produção', icon: Clapperboard },
      { to: '/fila', label: 'Fila de vídeos', icon: ListVideo },
      { to: '/pesquisas', label: 'Pesquisas e pautas', icon: Search },
      { to: '/roteiros', label: 'Roteiros', icon: FileText },
      { to: '/storyboards', label: 'Storyboards', icon: PanelsTopLeft },
      { to: '/videos', label: 'Biblioteca de vídeos', icon: Film },
    ],
  },
  {
    title: 'Distribuição e resultado',
    items: [
      { to: '/canais', label: 'Canais e redes sociais', icon: Share2 },
      { to: '/calendario', label: 'Calendário de publicações', icon: CalendarDays },
      { to: '/analytics', label: 'Analytics', icon: BarChart3 },
      { to: '/financeiro', label: 'Financeiro', icon: Wallet },
    ],
  },
  {
    title: 'Sistema',
    items: [
      { to: '/agentes', label: 'Agentes de IA', icon: Bot },
      { to: '/configuracoes', label: 'Configurações', icon: Settings },
      { to: '/logs', label: 'Logs e monitoramento', icon: Activity },
    ],
  },
];

function titleFor(pathname: string): string {
  if (pathname.startsWith('/producao/')) return 'Detalhes da produção';
  if (pathname.startsWith('/roteiros/')) return 'Editor de roteiro';
  if (pathname.startsWith('/storyboards/')) return 'Editor de storyboard';
  if (pathname.startsWith('/pesquisas/')) return 'Pesquisa';
  if (pathname.startsWith('/canais')) return 'Canais e redes sociais';
  const all = NAV_GROUPS.flatMap((g) => g.items);
  const exact = all.find((i) => i.to === pathname);
  if (exact) return exact.label;
  const prefix = all.filter((i) => i.to !== '/' && pathname.startsWith(i.to)).sort((a, b) => b.to.length - a.to.length)[0];
  return prefix?.label ?? 'NEXUS';
}

export type DashboardSummary = {
  now: string;
  system: { workersEnabled: boolean; demoEnabled: boolean; paused: boolean; pauseIsAuto: boolean; pauseReason: string | null; blockReason: string | null; canStartRealProduction: boolean };
  production: any; channels: any; accounts: any; videos: any; publications: any; finance: any; analytics: any; upcoming: any; recentLogs: any[];
};

export default function Layout() {
  const { user, logout } = useAuth();
  const location = useLocation();
  const [open, setOpen] = useState(false);

  useEffect(() => { setOpen(false); }, [location.pathname]);

  const summary = useQuery({
    queryKey: ['dashboard-summary'],
    queryFn: () => api<DashboardSummary>('/dashboard/summary'),
    refetchInterval: 30000,
    staleTime: 8000,
  });

  const sys = summary.data?.system;
  const title = titleFor(location.pathname);

  return (
    <div className="app-shell">
      <aside className={`sidebar ${open ? 'open' : ''}`}>
        <div className="brand">
          <div className="brand-mark">
            <Sparkles size={19} />
          </div>
          <div>
            <div className="brand-name">NEXUS</div>
            <div className="brand-sub">Fábrica de vídeos · IA</div>
          </div>
        </div>
        <nav className="nav" aria-label="Navegação principal">
          {NAV_GROUPS.map((group) => (
            <div className="nav-group" key={group.title}>
              <div className="nav-group-title">{group.title}</div>
              {group.items.map((item) => (
                <NavLink key={item.to} to={item.to} end={item.end} className={({ isActive }) => `nav-link ${isActive ? 'active' : ''}`}>
                  <item.icon size={16} />
                  <span>{item.label}</span>
                  {item.to === '/fila' && summary.data ? (
                    summary.data.production.active > 0 ? <span className="nav-badge">{summary.data.production.active}</span> : null
                  ) : null}
                </NavLink>
              ))}
            </div>
          ))}
        </nav>
        <div className="sidebar-foot">
          <div className="sidebar-status">
            <span className={`dot ${summary.isError ? 'red' : summary.data ? (sys?.paused ? 'amber' : 'green') : ''}`} />
            <span>{summary.isError ? 'API indisponível' : summary.data ? (sys?.paused ? 'Automação pausada' : 'Sistema operacional') : 'Conectando…'}</span>
          </div>
          <div className="sidebar-status mt-8" style={{ gap: 6 }}>
            <Database size={11} /> <span>Neon PostgreSQL · v1.0</span>
          </div>
        </div>
      </aside>
      {open && <div className="scrim show" onClick={() => setOpen(false)} />}

      <div className="main">
        <header className="topbar">
          <button className="btn btn-ghost btn-icon menu-btn" onClick={() => setOpen((v) => !v)} aria-label="Abrir menu">
            {open ? <X size={18} /> : <Menu size={18} />}
          </button>
          <div>
            <div className="topbar-title">{title}</div>
          </div>
          <div className="topbar-right">
            {summary.isFetching && !summary.data ? <Spinner /> : null}
            {sys && (
              <>
                {!sys.workersEnabled && <span className="badge badge-amber" title="WORKERS_ENABLED=false: nenhuma produção ou publicação é processada automaticamente.">Workers desligados</span>}
                {sys.paused && (
                  <span className="badge badge-amber" title={sys.pauseReason ?? 'Automação pausada'}>
                    <PauseCircle size={12} /> {sys.pauseIsAuto ? 'Pausa automática' : 'Pausa manual'}
                  </span>
                )}
                {sys.demoEnabled && <span className="badge badge-demo" title="Modo demonstração habilitado nas configurações">DEMO ON</span>}
              </>
            )}
            <div className="user-chip" title={user?.email}>
              <div className="avatar">{initials(user?.name)}</div>
              <div className="user-meta" style={{ lineHeight: 1.15 }}>
                <div style={{ fontSize: 12.5, fontWeight: 600 }}>{user?.name}</div>
                <div style={{ fontSize: 10.5 }} className="dim">{user?.email}</div>
              </div>
              <button className="btn btn-ghost btn-icon btn-sm" onClick={logout} title="Sair" aria-label="Sair"><LogOut size={15} /></button>
            </div>
          </div>
        </header>
        <main className="content">
          <Outlet />
        </main>
      </div>
    </div>
  );
}
