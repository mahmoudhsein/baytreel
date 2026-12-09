import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import { i18n } from '@/i18n'
import FindingTags from '../FindingTags.vue'
import ListingThumb from '../ListingThumb.vue'

describe('finding tags and thumbnails', () => {
  it('names the action and severity as the design draws them', () => {
    const tags = mount(FindingTags, {
      props: { action: 'check', severity: 'serious' },
      global: { plugins: [i18n] },
    })
    expect(tags.find('.kind.check').text()).toBe('Check')
    expect(tags.find('.sev.serious').text()).toBe('Serious')
  })

  it('shows a placeholder when a photo is missing or fails to load', async () => {
    const thumb = mount(ListingThumb, { props: { src: 'https://agency.example/1.jpg' } })
    await thumb.find('img').trigger('error')
    expect(thumb.find('img').exists()).toBe(false)
    expect(thumb.find('svg').exists()).toBe(true)
  })
})
