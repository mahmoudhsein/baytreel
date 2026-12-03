<script setup lang="ts">
import { useI18n } from 'vue-i18n'
import type { FindingKind, FindingSeverity } from '@/api/listings'
import AppIcon, { type IconName } from '@/core/components/AppIcon.vue'

/**
 * How sure a check is (kind) and how much it matters (severity), drawn as in the product design:
 * confirmed is solid, likely is amber, verify is an outline; severity is one to three bars.
 */
defineProps<{ kind: FindingKind; severity: FindingSeverity }>()
const { t } = useI18n()
const kindIcon: Record<FindingKind, IconName> = { confirmed: 'check', likely: 'eye', verify: 'search' }
</script>

<template>
  <span class="tags">
    <span class="kind" :class="kind" :data-test="`kind-${kind}`"
      ><AppIcon :name="kindIcon[kind]" small />{{ t(`findings.kinds.${kind}`) }}</span
    >
    <span class="sev" :class="severity"
      ><i aria-hidden="true"><b></b><b></b><b></b></i
      >{{ t(`findings.severities.${severity}`) }}</span
    >
  </span>
</template>

<style scoped>
.tags {
  display: inline-flex;
  flex-wrap: wrap;
  align-items: center;
  gap: 8px;
}

.kind {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  padding: 2px 9px 2px 7px;
  border-radius: 7px;
  font-size: 12.5px;
  font-weight: 600;
  line-height: 1.6;
  white-space: nowrap;
}

.kind.confirmed {
  background: var(--sea-strong);
  color: var(--on-sea);
}

.kind.likely {
  background: var(--amber-tint);
  box-shadow: inset 0 0 0 1px color-mix(in srgb, var(--amber) 45%, transparent);
  color: var(--amber);
}

.kind.verify {
  box-shadow: inset 0 0 0 1.5px var(--slate);
  color: var(--slate);
}

.sev {
  display: inline-flex;
  align-items: center;
  gap: 5px;
  color: var(--soft);
  font-size: 12.5px;
  white-space: nowrap;
}

.sev i {
  display: inline-flex;
  align-items: flex-end;
  gap: 2px;
  block-size: 12px;
}

.sev b {
  inline-size: 3px;
  border-radius: 1px;
  background: var(--line);
}

.sev b:nth-child(1) {
  block-size: 5px;
}

.sev b:nth-child(2) {
  block-size: 8px;
}

.sev b:nth-child(3) {
  block-size: 12px;
}

.sev.serious {
  color: var(--coral);
}

.sev.serious b {
  background: var(--coral);
}

.sev.missing b:nth-child(-n + 2) {
  background: var(--amber);
}

.sev.polish b:nth-child(1) {
  background: var(--soft);
}
</style>
