<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useI18n } from 'vue-i18n'
import { useRoute } from 'vue-router'
import {
  decideDuplicates,
  getDuplicateGroup,
  getDuplicates,
  undoDuplicates,
  type DuplicateGroup,
  type DuplicateListing,
} from '@/api/fix'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import BackLink from '@/core/components/BackLink.vue'
import EmptyState from '@/core/components/EmptyState.vue'
import ListingThumb from '@/core/listings/ListingThumb.vue'
import { factRows } from '@/core/listings/listingFacts'
import { formatPrice } from '@/core/listings/price'
import { formatDateTime, formatNumber } from '@/core/format'
import { useAuthStore } from '@/core/stores/auth'

/**
 * Possible duplicates (architecture §5): listings that look like the same property, side by side.
 * The reviewer keeps one (the others go into the export as "take down, duplicate of …") or says
 * they are different. Nothing changes on a listing here; a decision can be undone until exported.
 */
const { t, te, locale } = useI18n()
const route = useRoute()
const auth = useAuthStore()

const groups = ref<DuplicateGroup[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)
const busy = ref<string | null>(null)
const groupErrors = ref<Record<string, string>>({})

/** Opened from one listing's finding: show just that group, decided or not. */
const onlyKey = computed(() => (typeof route.query.group === 'string' ? route.query.group : null))

async function load() {
  loading.value = true
  errorKey.value = null
  try {
    groups.value = onlyKey.value ? [await getDuplicateGroup(onlyKey.value)] : await getDuplicates()
  } catch (error) {
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

watch(onlyKey, () => void load(), { immediate: true })

function replace(updated: DuplicateGroup) {
  groups.value = groups.value.map((g) => (g.key === updated.key ? updated : g))
}

async function run(group: DuplicateGroup, action: () => Promise<DuplicateGroup | void>) {
  busy.value = group.key
  delete groupErrors.value[group.key]
  try {
    const updated = await action()
    if (updated) replace(updated)
  } catch (error) {
    groupErrors.value[group.key] = errorMessageKey(error)
  } finally {
    busy.value = null
  }
}

const keep = (group: DuplicateGroup, listing: DuplicateListing) =>
  run(group, () => decideDuplicates(group.key, { action: 'keep', keep: listing.id }))

const notDuplicates = (group: DuplicateGroup) =>
  run(group, () => decideDuplicates(group.key, { action: 'not_duplicates' }))

const undo = (group: DuplicateGroup) =>
  run(group, async () => {
    await undoDuplicates(group.key)
    replace({ ...group, status: 'open', keptListingId: null })
  })

const price = (l: DuplicateListing) =>
  formatPrice(l.priceAmount, l.priceCurrency, l.pricePeriod, locale.value, t)

const facts = (l: DuplicateListing) =>
  factRows(l.attributes, l.category, t, te).filter((f) => f.value)

/** Facts whose value isn't the same on every listing of the group, to draw the eye. */
function differs(group: DuplicateGroup, name: string): boolean {
  const values = new Set(group.listings.map((l) => String(l.attributes[name] ?? '')))
  return values.size > 1
}

const priceDiffers = (group: DuplicateGroup) =>
  new Set(group.listings.map((l) => l.priceAmount)).size > 1

const reasons = (group: DuplicateGroup) =>
  group.reasons.map((r) =>
    te(`fix.duplicates.reasons.${r}`) ? t(`fix.duplicates.reasons.${r}`) : r,
  )
</script>

<template>
  <div class="stack">
    <BackLink :to="{ name: 'fix-queue' }" :label="t('fix.review.backToQueue')" />
    <div class="card intro">
      <p class="muted small">{{ t('fix.duplicates.intro') }}</p>
      <RouterLink v-if="onlyKey" :to="{ name: 'fix-duplicates' }" class="btn btn-small">
        {{ t('fix.duplicates.all') }}
      </RouterLink>
    </div>

    <p v-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
    <p v-else-if="loading && groups.length === 0" class="muted">{{ t('admin.loading') }}</p>
    <EmptyState
      v-else-if="groups.length === 0"
      class="card"
      icon="check"
      :text="t('fix.duplicates.empty')"
      data-test="empty"
    />

    <section
      v-for="group in groups"
      :key="group.key"
      class="card stack group"
      :data-test="`group-${group.key}`"
    >
      <div class="row wrap head">
        <strong>{{
          t(
            'fix.duplicates.groupTitle',
            { n: formatNumber(group.listings.length, locale) },
            group.listings.length,
          )
        }}</strong>
        <span v-for="reason in reasons(group)" :key="reason" class="badge badge-amber">{{
          reason
        }}</span>
      </div>

      <div class="tiles">
        <article
          v-for="listing in group.listings"
          :key="listing.id"
          :class="[
            'tile',
            {
              kept: group.status === 'kept' && group.keptListingId === listing.id,
              removed: group.status === 'kept' && group.keptListingId !== listing.id,
            },
          ]"
          :data-test="`tile-${listing.id}`"
        >
          <ListingThumb :src="listing.photoUrls[0]" large />
          <div class="row wrap tags">
            <bdi v-if="listing.ref" class="ref ltr">{{ listing.ref }}</bdi>
            <span
              v-if="group.status === 'kept'"
              :class="['badge', group.keptListingId === listing.id ? 'badge-ok' : 'badge-bad']"
              data-test="tile-status"
            >
              {{
                group.keptListingId === listing.id
                  ? t('fix.duplicates.keptBadge')
                  : t('fix.duplicates.removeBadge')
              }}
            </span>
          </div>
          <strong class="title"
            ><bdi>{{ listing.title || t('listings.untitled') }}</bdi></strong
          >
          <bdi
            v-if="price(listing)"
            :class="['price', 'num', { diff: priceDiffers(group) }]"
            dir="auto"
            data-test="price"
            >{{ price(listing) }}</bdi
          >
          <span v-if="listing.location" class="muted small"
            ><bdi>{{ listing.location }}</bdi></span
          >
          <dl class="facts small">
            <template v-for="fact in facts(listing)" :key="fact.name">
              <dt class="muted">{{ fact.label }}</dt>
              <dd :class="{ diff: differs(group, fact.name) }">
                <bdi>{{ fact.value }}</bdi>
              </dd>
            </template>
          </dl>
          <p class="muted small">
            {{
              t('fix.duplicates.firstSeen', { when: formatDateTime(listing.firstSeenAt, locale) })
            }}
          </p>
          <div class="row wrap links">
            <RouterLink :to="{ name: 'listing', params: { id: listing.id } }" class="small">{{
              t('fix.duplicates.open')
            }}</RouterLink>
            <a
              v-if="listing.link"
              :href="listing.link"
              target="_blank"
              rel="noopener noreferrer"
              class="small"
              >{{ t('fix.duplicates.onSite') }}</a
            >
          </div>
          <button
            v-if="auth.canReview && group.status === 'open'"
            type="button"
            class="btn btn-small btn-ok"
            :disabled="busy === group.key"
            :data-test="`keep-${listing.id}`"
            @click="keep(group, listing)"
          >
            <AppIcon name="check" small />{{ t('fix.duplicates.keep') }}
          </button>
        </article>
      </div>

      <p v-if="groupErrors[group.key]" class="error-text" role="alert">
        {{ t(groupErrors[group.key]!) }}
      </p>
      <div class="row wrap actions">
        <template v-if="group.status === 'open'">
          <span class="muted small spacer">{{ t('fix.duplicates.keepHint') }}</span>
          <button
            v-if="auth.canReview"
            type="button"
            class="btn btn-small btn-ghost"
            :disabled="busy === group.key"
            data-test="not-duplicates"
            @click="notDuplicates(group)"
          >
            {{ t('fix.duplicates.notDuplicates') }}
          </button>
        </template>
        <template v-else>
          <span class="small spacer" data-test="decision">{{
            group.status === 'kept'
              ? t('fix.duplicates.keptDone', { n: group.listings.length - 1 })
              : t('fix.duplicates.notDuplicatesDone')
          }}</span>
          <span v-if="group.exported" class="badge badge-sea">{{ t('fix.review.exported') }}</span>
          <button
            v-else-if="auth.canReview"
            type="button"
            class="btn btn-small btn-ghost"
            :disabled="busy === group.key"
            data-test="undo"
            @click="undo(group)"
          >
            {{ t('fix.review.undo') }}
          </button>
        </template>
      </div>
    </section>
  </div>
</template>

<style scoped>
.intro {
  display: flex;
  flex-wrap: wrap;
  gap: 8px 16px;
  align-items: center;
  justify-content: space-between;
}

.intro p {
  margin: 0;
  flex: 1 1 16rem;
}

.head {
  gap: 6px;
  align-items: center;
}

.tiles {
  display: grid;
  gap: 12px;
  grid-template-columns: repeat(auto-fill, minmax(min(100%, 15rem), 1fr));
}

.tile {
  display: flex;
  flex-direction: column;
  gap: 6px;
  padding: 10px;
  border: 1px solid var(--line);
  border-radius: var(--radius-sm);
}

.tile.kept {
  border-color: var(--ok);
}

.tile.removed {
  opacity: 0.7;
}

.tile .btn {
  margin-block-start: auto;
}

.tags {
  gap: 6px;
  align-items: center;
}

.ref {
  color: var(--soft);
  font-size: 13px;
  font-weight: 600;
}

.title {
  font-weight: 600;
  overflow-wrap: anywhere;
}

.price {
  font-weight: 600;
}

.facts {
  display: grid;
  grid-template-columns: auto 1fr;
  gap: 2px 10px;
  margin: 0;
}

.facts dd {
  margin: 0;
}

.diff {
  color: var(--amber);
  font-weight: 600;
}

.tile p {
  margin: 0;
}

.links {
  gap: 12px;
}

.actions {
  gap: 6px;
  align-items: center;
}
</style>
