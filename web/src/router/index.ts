import { createRouter, createWebHistory } from 'vue-router'
import HomeView from '@/core/views/HomeView.vue'

// Product areas (fix, studio, assistant) are lazy-loaded routes added with each product, so an
// agency without a product never downloads its code.
const router = createRouter({
  history: createWebHistory(import.meta.env.BASE_URL),
  routes: [{ path: '/', name: 'home', component: HomeView }],
})

export default router
