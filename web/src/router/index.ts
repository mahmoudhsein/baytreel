import { createRouter, createWebHistory } from 'vue-router'
import HomeView from '@/core/views/HomeView.vue'
import { useAuthStore } from '@/core/stores/auth'
import { resolveNavigation } from './guard'

// Product areas (fix, studio, assistant) are lazy-loaded routes added with each product, so an
// agency without a product never downloads its code.
const router = createRouter({
  history: createWebHistory(import.meta.env.BASE_URL),
  routes: [
    { path: '/', name: 'home', component: HomeView },
    {
      path: '/sign-in',
      name: 'sign-in',
      component: () => import('@/core/views/SignInView.vue'),
      meta: { guestOnly: true },
    },
    {
      path: '/admin',
      name: 'admin',
      component: () => import('@/core/views/AdminView.vue'),
      meta: { requiresAdmin: true },
    },
    {
      path: '/:path(.*)*',
      name: 'not-found',
      component: () => import('@/core/views/NotFoundView.vue'),
    },
  ],
})

router.beforeEach(async (to) => {
  const auth = useAuthStore()
  await auth.ensureMeLoaded()
  return resolveNavigation(to, {
    isAuthenticated: auth.isAuthenticated,
    isPlatformAdmin: auth.isPlatformAdmin,
  })
})

export default router
