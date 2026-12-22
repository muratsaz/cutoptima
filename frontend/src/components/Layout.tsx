import React, { useState } from 'react';
import { NavLink, Outlet } from 'react-router-dom';
import {
  BarChart3,
  Boxes,
  CheckSquare,
  ClipboardList,
  Cpu,
  History,
  LogOut,
  Menu,
  Scissors,
  Settings,
  X,
} from 'lucide-react';
import { useAuth } from '../context/AuthContext';
import { canRunOptimization } from '../lib/rbac';

export const Layout: React.FC = () => {
  const { user, logout } = useAuth();
  const [drawerOpen, setDrawerOpen] = useState(false);

  const navItems = [
    { to: '/', label: 'KPI Dashboard', icon: BarChart3, show: true },
    { to: '/stocks', label: 'Stok & Artıklar', icon: Boxes, show: true },
    { to: '/orders', label: 'Siparişler', icon: ClipboardList, show: true },
    { to: '/optimize', label: 'Kesim Optimizasyonu', icon: Cpu, show: canRunOptimization(user?.role) },
    { to: '/operator', label: 'Operatör Ekranı', icon: CheckSquare, show: true },
    { to: '/jobs', label: 'İş Geçmişi & Harita', icon: History, show: true },
    { to: '/master-data', label: 'Malzeme & Makineler', icon: Settings, show: true },
  ].filter((item) => item.show);

  const renderLinks = () => (
    <nav className="flex-1 px-3 py-4 space-y-1">
      {navItems.map(({ to, label, icon: Icon }) => (
        <NavLink
          key={to}
          to={to}
          end={to === '/'}
          onClick={() => setDrawerOpen(false)}
          className={({ isActive }) =>
            `flex items-center gap-3 px-3 py-2.5 rounded-lg text-sm font-medium transition-colors ${
              isActive
                ? 'bg-indigo-600 text-white shadow-sm'
                : 'text-slate-300 hover:bg-slate-800 hover:text-white'
            }`
          }
        >
          <Icon className="w-4 h-4 shrink-0" />
          <span>{label}</span>
        </NavLink>
      ))}
    </nav>
  );

  return (
    <div className="min-h-screen flex bg-slate-50">
      {/* Desktop Sidebar */}
      <aside className="hidden lg:flex lg:flex-col lg:w-64 bg-slate-900 text-white shrink-0">
        <div className="h-16 flex items-center gap-2.5 px-5 border-b border-slate-800">
          <div className="w-8 h-8 rounded-lg bg-indigo-500 flex items-center justify-center">
            <Scissors className="w-4 h-4 text-white" />
          </div>
          <div>
            <div className="font-bold tracking-tight text-base leading-none">CutOptima</div>
            <div className="text-[11px] text-slate-400 mt-0.5">1D & 2D Kesim Platformu</div>
          </div>
        </div>
        {renderLinks()}
        <div className="p-4 border-t border-slate-800">
          <div className="flex items-center justify-between gap-2">
            <div className="min-w-0">
              <div className="text-sm font-medium truncate">{user?.fullName}</div>
              <div className="text-xs text-slate-400 flex items-center gap-1.5 mt-0.5">
                <span className="inline-block px-1.5 py-0.5 rounded bg-slate-800 text-indigo-300 font-semibold">
                  {user?.role}
                </span>
                <span className="truncate">{user?.username}</span>
              </div>
            </div>
            <button
              type="button"
              onClick={() => void logout()}
              title="Çıkış Yap"
              className="p-2 rounded-lg text-slate-400 hover:text-white hover:bg-slate-800"
            >
              <LogOut className="w-4 h-4" />
            </button>
          </div>
        </div>
      </aside>

      {/* Mobile Drawer */}
      {drawerOpen && (
        <div className="fixed inset-0 z-50 lg:hidden flex">
          <div className="fixed inset-0 bg-slate-900/60" onClick={() => setDrawerOpen(false)} />
          <div className="relative w-64 max-w-[80vw] bg-slate-900 text-white flex flex-col z-10">
            <div className="h-14 flex items-center justify-between px-4 border-b border-slate-800">
              <span className="font-bold flex items-center gap-2">
                <Scissors className="w-4 h-4 text-indigo-400" /> CutOptima
              </span>
              <button type="button" onClick={() => setDrawerOpen(false)} className="p-1.5 text-slate-400">
                <X className="w-5 h-5" />
              </button>
            </div>
            {renderLinks()}
            <div className="p-4 border-t border-slate-800 flex items-center justify-between">
              <div className="text-xs">
                <div className="font-semibold text-white">{user?.fullName}</div>
                <div className="text-indigo-300">{user?.role}</div>
              </div>
              <button
                type="button"
                onClick={() => void logout()}
                className="px-2.5 py-1.5 rounded bg-slate-800 text-xs text-slate-200 hover:bg-slate-700"
              >
                Çıkış
              </button>
            </div>
          </div>
        </div>
      )}

      {/* Main Content */}
      <div className="flex-1 flex flex-col min-w-0">
        <header className="lg:hidden h-14 bg-white border-b border-slate-200 flex items-center justify-between px-4 sticky top-0 z-30">
          <button
            type="button"
            onClick={() => setDrawerOpen(true)}
            aria-label="Menüyü Aç"
            className="p-2 -ml-2 rounded-lg text-slate-700 hover:bg-slate-100"
          >
            <Menu className="w-5 h-5" />
          </button>
          <span className="font-bold text-slate-900">CutOptima</span>
          <span className="text-xs font-semibold px-2 py-0.5 rounded-full bg-indigo-50 text-indigo-700">
            {user?.role}
          </span>
        </header>

        <main className="flex-1 p-4 sm:p-6 lg:p-8 max-w-7xl w-full mx-auto">
          <Outlet />
        </main>
      </div>
    </div>
  );
};
