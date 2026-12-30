'use client';

import { create } from 'zustand';
import { persist, createJSONStorage } from 'zustand/middleware';

import { setAuthCookies, clearAuthCookies } from '@/lib/utils/cookies';
import type { User, Profile } from '@/lib/types/auth';
import type { SubscriptionTier } from '@/lib/types/common';

interface AuthState {
  user: User | null;
  accessToken: string | null;
  refreshToken: string | null;
  activeProfile: Profile | null;
  profiles: Profile[];
  subscriptionTier: SubscriptionTier | null;

  setAuth: (
    user: User,
    accessToken: string,
    refreshToken: string
  ) => void;
  setTokens: (accessToken: string, refreshToken: string) => void;
  setUser: (user: User) => void;
  setActiveProfile: (profile: Profile) => void;
  setProfiles: (profiles: Profile[]) => void;
  setSubscriptionTier: (tier: SubscriptionTier) => void;
  logout: () => void;
}

const STORAGE_KEY = 'streamvault-auth';

const initialState = {
  user: null,
  accessToken: null,
  refreshToken: null,
  activeProfile: null,
  profiles: [],
  subscriptionTier: null,
};

export const useAuthStore = create<AuthState>()(
  persist(
    (set) => ({
      ...initialState,

      // proxy.ts only sees the cookie, so it changes together with the tokens
      setAuth: (user, accessToken, refreshToken) => {
        setAuthCookies(accessToken);
        set({ user, accessToken, refreshToken, subscriptionTier: user.role as SubscriptionTier });
      },

      setTokens: (accessToken, refreshToken) => {
        setAuthCookies(accessToken);
        set({ accessToken, refreshToken });
      },

      setUser: (user) => set({ user }),

      setActiveProfile: (profile) => set({ activeProfile: profile }),

      setProfiles: (profiles) => set({ profiles }),

      setSubscriptionTier: (tier) => set({ subscriptionTier: tier }),

      logout: () => {
        clearAuthCookies();
        set(initialState);
      },
    }),
    {
      name: STORAGE_KEY,
      storage: createJSONStorage(() => localStorage),
      partialize: (state) => ({
        user: state.user,
        accessToken: state.accessToken,
        refreshToken: state.refreshToken,
        activeProfile: state.activeProfile,
        profiles: state.profiles,
        subscriptionTier: state.subscriptionTier,
      }),
    }
  )
);

// Every change writes the whole state to storage. A tab that still held old
// tokens would undo a refresh or a sign-out made in another tab.
if (typeof window !== 'undefined') {
  window.addEventListener('storage', (event) => {
    if (event.key !== STORAGE_KEY) return;

    const previousUserId = useAuthStore.getState().user?.id;
    useAuthStore.persist.rehydrate();
    // What this tab shows belongs to the previous account
    if (useAuthStore.getState().user?.id !== previousUserId) window.location.reload();
  });
}
