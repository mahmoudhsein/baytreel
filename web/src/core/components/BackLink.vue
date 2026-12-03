<script setup lang="ts">
import { useRouter, type RouteLocationRaw } from 'vue-router'
import AppIcon from '@/core/components/AppIcon.vue'

/**
 * "← Listings" at the top of a detail page. When the reader came from that list, it goes back in
 * history, so the list keeps its filters, page and scroll position; otherwise it opens the list.
 */
const props = defineProps<{ to: RouteLocationRaw & { name: string }; label: string }>()
const router = useRouter()

function cameFromTarget(): boolean {
  const back = (window.history.state as { back?: unknown } | null)?.back
  if (typeof back !== 'string') return false
  return router.resolve(back).name === props.to.name
}

function go(event: MouseEvent) {
  if (event.metaKey || event.ctrlKey || event.shiftKey || event.button !== 0) return
  event.preventDefault()
  if (cameFromTarget()) router.back()
  else router.push(props.to)
}
</script>

<template>
  <RouterLink v-slot="{ href }" :to="to" custom>
    <a :href="href" class="back small" data-test="back" @click="go">
      <AppIcon name="back" small flip />{{ label }}
    </a>
  </RouterLink>
</template>

<style scoped>
.back {
  display: inline-flex;
  align-items: center;
  gap: 4px;
  align-self: flex-start;
  color: var(--sea);
  text-decoration: none;
}
</style>
