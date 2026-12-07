<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import AgenciesPanel from '@/core/admin/AgenciesPanel.vue'
import SourcesPanel from '@/core/admin/SourcesPanel.vue'
import JobsPanel from '@/core/admin/JobsPanel.vue'
import AiUsagePanel from '@/core/admin/AiUsagePanel.vue'
import SignInEmailsPanel from '@/core/admin/SignInEmailsPanel.vue'

const { t } = useI18n()
const tabs = ['agencies', 'sources', 'jobs', 'aiUsage'] as const
type Tab = (typeof tabs)[number]
const active = ref<Tab>('agencies')
</script>

<template>
  <section class="stack">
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
    <template v-if="active === 'agencies'">
      <SignInEmailsPanel />
      <AgenciesPanel />
    </template>
    <SourcesPanel v-else-if="active === 'sources'" />
    <JobsPanel v-else-if="active === 'jobs'" />
    <AiUsagePanel v-else />
  </section>
</template>
