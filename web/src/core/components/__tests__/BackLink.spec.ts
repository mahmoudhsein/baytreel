import { describe, expect, it } from 'vitest'
import { defineComponent, h } from 'vue'
import { mount, flushPromises } from '@vue/test-utils'
import { createRouter, createWebHistory, RouterView } from 'vue-router'
import BackLink from '../BackLink.vue'

const Page = defineComponent({ render: () => h('p', 'page') })
const Detail = defineComponent({
  render: () => h(BackLink, { to: { name: 'listings' }, label: 'Listings' }),
})

function setup() {
  const router = createRouter({
    history: createWebHistory(),
    routes: [
      { path: '/', name: 'home', component: Page },
      { path: '/listings', name: 'listings', component: Page },
      { path: '/listings/:id', name: 'listing', component: Detail },
    ],
  })
  const wrapper = mount(defineComponent({ render: () => h(RouterView) }), {
    global: { plugins: [router] },
  })
  return { router, wrapper }
}

describe('BackLink', () => {
  it('goes back to the list the reader came from, keeping its filters', async () => {
    const { router, wrapper } = setup()
    await router.push('/listings?filter=open&page=3')
    await router.push('/listings/1')
    await flushPromises()

    await wrapper.find('[data-test="back"]').trigger('click', { button: 0 })
    await new Promise((r) => setTimeout(r, 50))
    await flushPromises()

    expect(router.currentRoute.value.fullPath).toBe('/listings?filter=open&page=3')
  })

  it('opens the list when the page was reached another way', async () => {
    const { router, wrapper } = setup()
    await router.push('/')
    await router.push('/listings/2')
    await flushPromises()

    await wrapper.find('[data-test="back"]').trigger('click', { button: 0 })
    await flushPromises()

    expect(router.currentRoute.value.fullPath).toBe('/listings')
  })
})
