<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AgenciesPanel from '@/core/admin/AgenciesPanel.vue'
import SourcesPanel from '@/core/admin/SourcesPanel.vue'
import JobsPanel from '@/core/admin/JobsPanel.vue'
import AiUsagePanel from '@/core/admin/AiUsagePanel.vue'

const { t } = useI18n()
const tabs = ['agencies', 'sources', 'jobs', 'aiUsage'] as const
type Tab = (typeof tabs)[number]
const active = ref<Tab>('agencies')
</script>

<template>
  <section class="stack">
    <h1>{{ t('admin.title') }}</h1>
    <nav class="tabs" role="tablist">
      <button
        v-for="tab in tabs"
        :key="tab"
        type="button"
        role="tab"
        class="tab"
        :aria-selected="active === tab"
        :data-test="`tab-${tab}`"
        @click="active = tab"
      >
        {{ t(`admin.tabs.${tab}`) }}
      </button>
    </nav>
    <AgenciesPanel v-if="active === 'agencies'" />
    <SourcesPanel v-else-if="active === 'sources'" />
    <JobsPanel v-else-if="active === 'jobs'" />
    <AiUsagePanel v-else />
  </section>
</template>

<style scoped>
.tabs {
  display: flex;
  gap: 0.5rem;
  flex-wrap: wrap;
  border-block-end: 1px solid var(--color-border);
}

.tab {
  padding: 0.5rem 0.75rem;
  border: 0;
  border-block-end: 2px solid transparent;
  background: none;
  color: var(--color-muted);
  font: inherit;
  font-weight: 600;
  cursor: pointer;
}

.tab[aria-selected='true'] {
  border-block-end-color: var(--color-accent);
  color: var(--color-text);
}
</style>
