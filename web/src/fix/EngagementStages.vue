<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { EngagementStage, StageState } from '@/api/fix'

/** The steps of a cleanup as a bar: done in green, the current one in sea, the rest grey. */
defineProps<{ stages: { stage: EngagementStage; state: StageState }[] }>()
const { t } = useI18n()
</script>

<template>
  <ol class="stages" data-test="stages">
    <li
      v-for="(s, i) in stages"
      :key="s.stage"
      :class="['stage', s.state]"
      :aria-current="s.state === 'now' ? 'step' : undefined"
      :data-test="`stage-${s.stage}`"
    >
      <span class="bar" aria-hidden="true"></span>
      <span class="small label">{{ i + 1 }}. {{ t(`fix.engagement.stages.${s.stage}`) }}</span>
      <span class="visually-hidden">{{ t(`fix.engagement.stageStates.${s.state}`) }}</span>
    </li>
  </ol>
</template>

<style scoped>
.stages {
  display: flex;
  flex-wrap: wrap;
  margin: 0;
  padding: 0;
  list-style: none;
}

.stage {
  display: flex;
  flex: 1;
  flex-direction: column;
  gap: 6px;
  min-inline-size: 64px;
}

.bar {
  block-size: 6px;
  margin-inline-end: 4px;
  border-radius: 3px;
  background: var(--line);
}

.done .bar {
  background: var(--ok);
}

.now .bar {
  background: var(--sea);
}

.todo .label {
  color: var(--soft);
}

.now .label {
  color: var(--sea);
  font-weight: 600;
}
</style>
