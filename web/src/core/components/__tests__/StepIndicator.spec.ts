import { describe, expect, it } from 'vitest'
import { mount } from '@vue/test-utils'
import StepIndicator from '../StepIndicator.vue'

const steps = [
  { key: 'a', label: 'One' },
  { key: 'b', label: 'Two' },
  { key: 'c', label: 'Three' },
]

describe('StepIndicator', () => {
  it('marks the current step and only lets steps already reached be clicked', async () => {
    const wrapper = mount(StepIndicator, { props: { steps, current: 1, reached: 1 } })

    expect(wrapper.find('[data-test=step-b]').attributes('aria-current')).toBe('step')
    expect(wrapper.find('[data-test=step-c]').attributes('disabled')).toBeDefined()
    await wrapper.find('[data-test=step-a]').trigger('click')
    expect(wrapper.emitted('select')).toEqual([[0]])
    await wrapper.find('[data-test=step-c]').trigger('click')
    expect(wrapper.emitted('select')).toHaveLength(1)
  })
})
