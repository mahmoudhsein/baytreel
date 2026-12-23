import { beforeEach, describe, expect, it, vi } from 'vitest'
import { flushPromises, mount } from '@vue/test-utils'
import { createPinia, setActivePinia } from 'pinia'
import { createMemoryHistory, createRouter } from 'vue-router'
import { i18n } from '@/i18n'
import { useAgencyStore } from '@/core/stores/agency'
import { useFixCountsStore } from '@/core/stores/fixCounts'
import TopBarTools from '../TopBarTools.vue'

vi.mock('@/api/assistant', () => ({
  getLeads: async () => ({
    counts: { new: 1, waiting: 0, closed: 0 },
    items: [
      {
        id: 'l1',
        number: 1,
        name: 'Rana',
        channel: 'whatsapp',
        status: 'new',
        phone: '+96170123456',
      },
      { id: 'l2', number: 2, name: 'Omar', channel: 'call', status: 'new', phone: '+96171000000' },
    ],
  }),
}))
vi.mock('@/api/listings', () => ({
  listListings: async () => ({ items: [], total: 0, page: 1, pageSize: 20 }),
}))

const page = { template: '<p>page</p>' }

async function mountTools(products: string[], toReview = 0) {
  setActivePinia(createPinia())
  const agency = useAgencyStore()
  agency.products = products as never
  useFixCountsStore().toReview = toReview
  const router = createRouter({
    history: createMemoryHistory(),
    routes: [
      'home',
      'listings',
      'listing',
      'assistant-leads',
      'assistant-lead',
      'assistant-lead-new',
      'fix-queue',
      'studio-social',
    ].map((name) => ({ path: `/${name}/:id?`, name, component: page })),
  })
  await router.push('/home')
  const wrapper = mount(TopBarTools, {
    global: { plugins: [i18n, router] },
    attachTo: document.body,
  })
  await flushPromises()
  return wrapper
}

describe('TopBarTools', () => {
  beforeEach(() => (i18n.global.locale.value = 'en'))

  it('counts new WhatsApp leads and findings in the bell, and hides the count at zero', async () => {
    const wrapper = await mountTools(['assistant', 'fix'], 3)
    expect(wrapper.find('[data-test=top-bell-count]').text()).toBe('4')
    await wrapper.find('[data-test=top-bell]').trigger('click')
    expect(wrapper.find('[data-test=top-alert-leads]').text()).toContain('1 new WhatsApp lead')
    expect(wrapper.find('[data-test=top-alert-findings]').text()).toContain('3 findings')

    const quiet = await mountTools(['fix'], 0)
    expect(quiet.find('[data-test=top-bell-count]').exists()).toBe(false)
  })

  it('finds leads by name or phone and offers the New menu', async () => {
    const wrapper = await mountTools(['assistant', 'studio'])
    await wrapper.find('[data-test=top-search]').setValue('7012')
    await wrapper.find('[data-test=top-search]').trigger('focus')
    await flushPromises()
    expect(wrapper.find('[data-test=top-results]').text()).toContain('Rana')
    expect(wrapper.find('[data-test=top-results]').text()).not.toContain('Omar')

    await wrapper.find('[data-test=top-new]').trigger('click')
    expect(wrapper.find('[data-test=top-new-lead]').text()).toBe('Add lead')
    expect(wrapper.find('[data-test=top-new-post]').text()).toBe('Create post')
  })
})
