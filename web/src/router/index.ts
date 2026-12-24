import { createRouter, createWebHistory } from 'vue-router'
import HomeView from '@/core/views/HomeView.vue'
import { useAuthStore } from '@/core/stores/auth'
import { resolveNavigation } from './guard'

// Product areas (fix, studio, assistant) are lazy-loaded routes added with each product, so an
// agency without a product never downloads its code.
const router = createRouter({
  history: createWebHistory(import.meta.env.BASE_URL),
  // Going back (browser or a "← Listings" link) returns to where the list was scrolled.
  scrollBehavior: (_to, _from, savedPosition) => savedPosition ?? { top: 0 },
  routes: [
    {
      path: '/',
      name: 'home',
      component: HomeView,
      meta: { requiresAuth: true, titleKey: 'nav.today' },
    },
    {
      path: '/sign-in',
      name: 'sign-in',
      component: () => import('@/core/views/SignInView.vue'),
      meta: { guestOnly: true, bare: true },
    },
    {
      path: '/staff-sign-in',
      name: 'staff-sign-in',
      component: () => import('@/core/views/StaffSignInView.vue'),
      meta: { guestOnly: true, bare: true },
    },
    {
      path: '/more',
      name: 'more',
      component: () => import('@/core/views/MoreView.vue'),
      meta: { requiresAuth: true, titleKey: 'nav.more' },
    },
    {
      path: '/listings',
      name: 'listings',
      component: () => import('@/core/listings/ListingsView.vue'),
      meta: { requiresAuth: true, requiresAgency: true, titleKey: 'listings.title' },
    },
    {
      path: '/listings/:id',
      name: 'listing',
      component: () => import('@/core/listings/ListingView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'listings.detailTitle',
        section: 'listings',
      },
    },
    { path: '/fix/overview', redirect: { name: 'fix-queue' } },
    {
      path: '/fix/review',
      name: 'fix-queue',
      component: () => import('@/fix/FixOverviewView.vue'),
      meta: { requiresAuth: true, requiresAgency: true, titleKey: 'fix.queue.title' },
    },
    {
      path: '/fix/review/listings',
      name: 'fix-listings',
      component: () => import('@/fix/FixQueueView.vue'),
      meta: {
        listDetail: true,
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'fix.overview.allListings',
        section: 'fix-queue',
      },
    },
    {
      path: '/fix/review/issues/:kind(confirmed|likely|verify)/:code',
      name: 'fix-group',
      component: () => import('@/fix/FixGroupView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'fix.group.title',
        section: 'fix-queue',
      },
    },
    {
      path: '/fix/review/:id',
      name: 'fix-review',
      component: () => import('@/fix/FixReviewView.vue'),
      meta: {
        listDetail: true,
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'fix.review.title',
        section: 'fix-queue',
      },
    },
    {
      path: '/fix/duplicates',
      name: 'fix-duplicates',
      component: () => import('@/fix/FixDuplicatesView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'fix.duplicates.title',
        section: 'fix-queue',
      },
    },
    {
      path: '/fix/exports',
      name: 'fix-exports',
      component: () => import('@/fix/FixExportsView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'fix.exports.title',
      },
    },
    {
      path: '/assistant/leads',
      name: 'assistant-leads',
      component: () => import('@/assistant/AssistantLeadsView.vue'),
      meta: { requiresAuth: true, requiresAgency: true, titleKey: 'assistant.leads.title' },
    },
    {
      path: '/assistant/leads/new',
      name: 'assistant-lead-new',
      component: () => import('@/assistant/AssistantLeadsView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'assistant.leads.new',
        section: 'assistant-leads',
      },
    },
    {
      path: '/assistant/leads/:id',
      name: 'assistant-lead',
      component: () => import('@/assistant/AssistantLeadsView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'assistant.lead.title',
        section: 'assistant-leads',
      },
    },
    {
      path: '/assistant/settings',
      name: 'assistant-settings',
      component: () => import('@/assistant/AssistantSettingsView.vue'),
      meta: { requiresAuth: true, requiresAgency: true, titleKey: 'assistant.settings.title' },
    },
    {
      path: '/studio',
      name: 'studio-drafts',
      component: () => import('@/studio/StudioDraftsView.vue'),
      meta: { requiresAuth: true, requiresAgency: true, titleKey: 'studio.drafts.title' },
    },
    {
      path: '/studio/new',
      name: 'studio-new',
      component: () => import('@/studio/StudioDraftsView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'studio.note.title',
        section: 'studio-drafts',
      },
    },
    {
      path: '/studio/drafts/:id',
      name: 'studio-draft',
      component: () => import('@/studio/StudioDraftsView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'studio.draft.title',
        section: 'studio-drafts',
      },
    },
    {
      path: '/studio/social',
      name: 'studio-social',
      component: () => import('@/studio/StudioSocialView.vue'),
      meta: { requiresAuth: true, requiresAgency: true, titleKey: 'studio.social.title' },
    },
    {
      path: '/studio/social/new/:draftId',
      name: 'studio-post-new',
      component: () => import('@/studio/StudioSocialView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'studio.newPost.title',
        section: 'studio-social',
      },
    },
    {
      path: '/studio/social/new/listing/:listingId',
      name: 'studio-post-new-listing',
      component: () => import('@/studio/StudioSocialView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'studio.newPost.title',
        section: 'studio-social',
      },
    },
    {
      path: '/studio/recent',
      name: 'studio-recent',
      component: () => import('@/studio/StudioRecentPostsView.vue'),
      meta: { requiresAuth: true, requiresAgency: true, titleKey: 'studio.recent.title' },
    },
    {
      path: '/studio/recent/:id',
      name: 'studio-post',
      component: () => import('@/studio/StudioRecentPostsView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'studio.post.title',
        section: 'studio-recent',
      },
    },
    {
      path: '/studio/recent/:id/reel',
      name: 'studio-reel',
      component: () => import('@/studio/StudioReelView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'studio.reel.title',
        section: 'studio-recent',
      },
    },
    // Settings has one page so far; its section address opens it.
    { path: '/settings', redirect: { name: 'settings-profile' } },
    {
      path: '/fix/live',
      name: 'fix-live',
      component: () => import('@/fix/FixLiveView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'fix.live.title',
        section: 'fix-queue',
      },
    },
    {
      path: '/settings/profile',
      name: 'settings-profile',
      component: () => import('@/core/views/settings/AgencyProfileView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'settings.profile.title',
        section: 'settings',
      },
    },
    {
      path: '/settings/social',
      name: 'settings-social',
      component: () => import('@/core/views/settings/AgencyProfileView.vue'),
      meta: {
        requiresAuth: true,
        requiresAgency: true,
        titleKey: 'settings.profile.title',
        section: 'settings',
      },
    },
    // The old single admin page now opens its first section.
    { path: '/admin', name: 'admin', redirect: { name: 'admin-agencies' } },
    ...(
      [
        ['agencies', 'admin-agencies', 'agencies'],
        ['sources', 'admin-sources', 'sources'],
        ['jobs', 'admin-jobs', 'jobs'],
        ['ai-usage', 'admin-ai-usage', 'aiUsage'],
      ] as const
    ).map(([path, name, section]) => ({
      path: `/admin/${path}`,
      name,
      component: () => import('@/core/views/AdminView.vue'),
      props: { section },
      meta: { requiresAdmin: true, titleKey: `admin.tabs.${section}` },
    })),
    {
      path: '/:path(.*)*',
      name: 'not-found',
      component: () => import('@/core/views/NotFoundView.vue'),
      meta: { titleKey: 'notFound.title' },
    },
  ],
})

router.beforeEach(async (to) => {
  const auth = useAuthStore()
  await auth.ensureMeLoaded()
  return resolveNavigation(to, {
    isAuthenticated: auth.isAuthenticated,
    isPlatformAdmin: auth.isPlatformAdmin,
    hasAgency: auth.me ? auth.currentAgency !== null : undefined,
  })
})

export default router
