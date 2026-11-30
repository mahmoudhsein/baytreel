import { afterEach, describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import LanguageSwitch from '../LanguageSwitch.vue'
import { i18n, setLocale } from '@/i18n'

describe('LanguageSwitch', () => {
  afterEach(() => setLocale('en'))

  it('offers English and Arabic', () => {
    const wrapper = mount(LanguageSwitch, { global: { plugins: [i18n] } })

    expect(wrapper.findAll('option').map((o) => o.attributes('value'))).toEqual(['en', 'ar'])
  })

  it('switches to Arabic with right-to-left layout', async () => {
    const wrapper = mount(LanguageSwitch, { global: { plugins: [i18n] } })

    await wrapper.find('select').setValue('ar')

    expect(i18n.global.locale.value).toBe('ar')
    expect(document.documentElement.dir).toBe('rtl')
  })
})
