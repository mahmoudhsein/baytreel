<script setup lang="ts">
import AgenciesPanel from '@/core/admin/AgenciesPanel.vue'
import SourcesPanel from '@/core/admin/SourcesPanel.vue'
import JobsPanel from '@/core/admin/JobsPanel.vue'
import AiUsagePanel from '@/core/admin/AiUsagePanel.vue'

/** One admin section per page; the side menu picks which. */
defineProps<{ section: 'agencies' | 'sources' | 'jobs' | 'aiUsage' }>()
</script>

<template>
  <section class="stack">
    <AgenciesPanel v-if="section === 'agencies'" />
    <SourcesPanel v-else-if="section === 'sources'" />
    <JobsPanel v-else-if="section === 'jobs'" />
    <AiUsagePanel v-else />
  </section>
</template>
