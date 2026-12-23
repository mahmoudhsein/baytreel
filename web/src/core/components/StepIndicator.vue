<script setup lang="ts">
import { computed } from 'vue'
import AppIcon from '@/core/components/AppIcon.vue'

/**
 * The steps of a flow, in order: "1 Choose · 2 Settings · 3 Share". The person can go back to any step already
 * reached; a step further on stays unavailable until the flow gets there. The page decides what each step shows
 * and when `reached` grows, so every stepper in the app looks and behaves the same.
 */
const props = defineProps<{
  steps: { key: string; label: string }[]
  /** Index (from 0) of the step on screen. */
  current: number
  /** Index of the furthest step the person has got to; steps up to it can be clicked. */
  reached: number
}>()
const emit = defineEmits<{ select: [index: number] }>()

const items = computed(() =>
  props.steps.map((s, i) => ({ ...s, index: i, done: i < props.reached && i !== props.current, open: i <= props.reached })),
)
</script>

<template>
  <ol class="stepper" data-test="stepper">
    <li v-for="s in items" :key="s.key" class="entry">
      <button
        type="button"
        class="tab step"
        :class="{ now: s.index === current, done: s.done }"
        :disabled="!s.open"
        :aria-selected="s.index === current"
        :aria-current="s.index === current ? 'step' : undefined"
        :data-test="`step-${s.key}`"
        @click="emit('select', s.index)"
      >
        <span class="num"><AppIcon v-if="s.done" name="check" small /><template v-else>{{ s.index + 1 }}</template></span>
        <span class="label">{{ s.label }}</span>
      </button>
    </li>
  </ol>
</template>

<style scoped>
.stepper {
  display: flex;
  gap: 6px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.entry {
  display: flex;
  flex: 1;
  min-inline-size: 0;
}

.step {
  display: flex;
  flex: 1;
  align-items: center;
  justify-content: center;
  gap: 8px;
  min-inline-size: 0;
  border-color: var(--line);
  color: var(--soft);
}

.step:disabled {
  opacity: 0.6;
}

.step.done {
  color: var(--ink);
}

.step.now,
.step.now[aria-selected='true'] {
  border-color: var(--sea);
  background: var(--sea-tint);
  color: var(--ink);
  font-weight: 600;
}

.num {
  display: inline-grid;
  place-items: center;
  flex: none;
  inline-size: 22px;
  block-size: 22px;
  border-radius: 50%;
  background: var(--line2);
  font-size: 12px;
}

.step.now .num {
  background: var(--sea);
  color: #fff;
}

.step.done .num {
  background: var(--sea-tint);
  color: var(--sea);
}

.label {
  overflow: hidden;
  text-overflow: ellipsis;
}

/* On a narrow phone only the current step keeps its name. */
@media (max-width: 480px) {
  .step:not(.now) .label {
    display: none;
  }
}
</style>
