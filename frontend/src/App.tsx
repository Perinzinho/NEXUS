import { Navigate, Route, Routes, useLocation } from 'react-router-dom';
import { Sparkles } from 'lucide-react';
import { useAuth } from './lib/auth';
import Layout from './components/Layout';
import Login from './pages/Login';
import Dashboard from './pages/Dashboard';
import Producao, { ProducaoDetalhe } from './pages/Producao';
import Fila from './pages/Fila';
import Videos from './pages/Videos';
import Pesquisas from './pages/Pesquisas';
import Roteiros, { RoteiroEditor } from './pages/Roteiros';
import Storyboards, { StoryboardEditor } from './pages/Storyboards';
import Agentes from './pages/Agentes';
import Canais from './pages/Canais';
import Calendario from './pages/Calendario';
import Analytics from './pages/Analytics';
import Financeiro from './pages/Financeiro';
import Configuracoes from './pages/Configuracoes';
import Logs from './pages/Logs';

function Splash() {
  return (
    <div style={{ minHeight: '100vh', display: 'grid', placeItems: 'center' }}>
      <div className="flex flex-col items-center gap-12">
        <div className="brand-mark" style={{ width: 52, height: 52 }}><Sparkles size={24} /></div>
        <div className="mono dim">carregando NEXUS…</div>
      </div>
    </div>
  );
}

function RequireAuth({ children }: { children: JSX.Element }) {
  const { user, loading } = useAuth();
  const location = useLocation();
  if (loading) return <Splash />;
  if (!user) return <Navigate to="/login" replace state={{ from: location.pathname + location.search }} />;
  return children;
}

export default function App() {
  return (
    <Routes>
      <Route path="/login" element={<Login />} />
      <Route element={<RequireAuth><Layout /></RequireAuth>}>
        <Route index element={<Dashboard />} />
        <Route path="producao" element={<Producao />} />
        <Route path="producao/:id" element={<ProducaoDetalhe />} />
        <Route path="fila" element={<Fila />} />
        <Route path="videos" element={<Videos />} />
        <Route path="pesquisas" element={<Pesquisas />} />
        <Route path="pesquisas/:id" element={<Pesquisas />} />
        <Route path="roteiros" element={<Roteiros />} />
        <Route path="roteiros/:id" element={<RoteiroEditor />} />
        <Route path="storyboards" element={<Storyboards />} />
        <Route path="storyboards/:scriptId" element={<StoryboardEditor />} />
        <Route path="canais" element={<Canais />} />
        <Route path="calendario" element={<Calendario />} />
        <Route path="analytics" element={<Analytics />} />
        <Route path="financeiro" element={<Financeiro />} />
        <Route path="configuracoes" element={<Configuracoes />} />
        <Route path="agentes" element={<Agentes />} />
        <Route path="logs" element={<Logs />} />
        <Route path="*" element={<Navigate to="/" replace />} />
      </Route>
    </Routes>
  );
}
