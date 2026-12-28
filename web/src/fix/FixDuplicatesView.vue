<script setup lang="ts">
import InfoTip from '@/core/components/InfoTip.vue'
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
import { reviewSelection } from './reviewCategories'

/**
 * Possible duplicates (architecture §5): listings that look like the same property, side by side.
 * The reviewer keeps one (the others go into the export as "take down, duplicate of …") or says
 * they are different. Nothing changes on a listing here; a decision can be undone until exported.
 */
const props = defineProps<{ embeddedGroupKey?: string }>()
const emit = defineEmits<{ decided: [group: DuplicateGroup]; undone: [group: DuplicateGroup] }>()
const embedded = computed(() => props.embeddedGroupKey !== undefined)

const { t, te, locale } = useI18n()
const route = useRoute()
const auth = useAuthStore()

const groups = ref<DuplicateGroup[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)
const busy = ref<string | null>(null)
const groupErrors = ref<Record<string, string>>({})
/** One group is on screen at a time; "Group X of N" counts the groups loaded when the page opened. */
const index = ref(0)
/** The listing picked to keep in each open group, saved with "Save and next group". */
const picked = ref<Record<string, string>>({})

/** Opened from one listing's finding: show just that group, decided or not. */
const onlyKey = computed(() => props.embeddedGroupKey ?? (typeof route.query.group === 'string' ? route.query.group : null))

async function load() {
  index.value = 0
  picked.value = {}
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

const current = computed(() => groups.value[index.value] ?? null)
const total = computed(() => groups.value.length)
const hasNext = computed(() => index.value < total.value - 1)

function next() {
  if (hasNext.value) index.value += 1
}

function previous() {
  if (index.value > 0) index.value -= 1
}

const pick = (group: DuplicateGroup, listing: DuplicateListing) => {
  picked.value = { ...picked.value, [group.key]: listing.id }
}

/** Saves the decision, then moves on to the next group. */
async function saveAndNext(group: DuplicateGroup, action: () => Promise<DuplicateGroup>) {
  await run(group, action)
  if (!groupErrors.value[group.key]) {
    const updated = groups.value.find((g) => g.key === group.key)
    if (updated) emit('decided', updated)
    next()
  }
}

const save = (group: DuplicateGroup) => {
  const keepId = picked.value[group.key]
  if (!keepId) return Promise.resolve()
  return saveAndNext(group, () => decideDuplicates(group.key, { action: 'keep', keep: keepId }))
}

const notDuplicates = (group: DuplicateGroup) =>
  saveAndNext(group, () => decideDuplicates(group.key, { action: 'not_duplicates' }))

const undo = (group: DuplicateGroup) =>
  run(group, async () => {
    await undoDuplicates(group.key)
    delete picked.value[group.key]
    const updated: DuplicateGroup = { ...group, status: 'open', keptListingId: null }
    replace(updated)
    emit('undone', updated)
  })

const price = (l: DuplicateListing) =>
  formatPrice(l.priceAmount, l.priceCurrency, l.pricePeriod, locale.value, t)

const facts = (l: DuplicateListing) =>
  factRows(l.attributes, l.category, t, te, l.title).filter((f) => f.value)

/** Facts whose value isn't the same on every listing of the group, to draw the eye. */
function differs(group: DuplicateGroup, name: string): boolean {
  const values = new Set(group.listings.map((l) => String(l.attributes[name] ?? '')))
  return values.size > 1
}

const priceDiffers = (group: DuplicateGroup) =>
  new Set(group.listings.map((l) => l.priceAmount)).size > 1

/** What a tile shows: keep / remove once decided, or the pending pick (keep) and the rest (remove) while open. */
function verdict(group: DuplicateGroup, listing: DuplicateListing): 'keep' | 'remove' | null {
  if (group.status === 'kept') return group.keptListingId === listing.id ? 'keep' : 'remove'
  if (group.status === 'open' && picked.value[group.key]) {
    return picked.value[group.key] === listing.id ? 'keep' : 'remove'
  }
  return null
}

const isKept = (group: DuplicateGroup, listing: DuplicateListing) =>
  verdict(group, listing) === 'keep'
const isRemoved = (group: DuplicateGroup, listing: DuplicateListing) =>
  group.status === 'kept' && verdict(group, listing) === 'remove'

const reasons = (group: DuplicateGroup) =>
  group.reasons.map((r) =>
    te(`fix.duplicates.reasons.${r}`) ? t(`fix.duplicates.reasons.${r}`) : r,
  )
</script>

<template>
  <div class="stack">
    <BackLink v-if="!embedded" :to="{ name: 'fix-queue', query: reviewSelection(route.query) }" :label="t('fix.review.backToQueue')" />
    <div v-if="!embedded" class="card intro">
      <InfoTip :text="t('fix.duplicates.intro')" />
      <RouterLink v-if="onlyKey" :to="{ name: 'fix-duplicates' }" class="btn">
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

    <template v-if="current">
      <div v-if="total > 1" class="row wrap pager" data-test="pager">
        <strong data-test="position">{{
          t('fix.duplicates.position', {
            n: formatNumber(index + 1, locale),
            total: formatNumber(total, locale),
          })
        }}</strong>
        <span class="spacer"></span>
        <button
          type="button"
          class="btn"
          :disabled="index === 0"
          data-test="previous"
          @click="previous"
        >
          <AppIcon name="back" small class="flip" />{{ t('fix.duplicates.previous') }}
        </button>
        <button type="button" class="btn" :disabled="!hasNext" data-test="skip" @click="next">
          {{ t('fix.duplicates.skip') }}<AppIcon name="arrow" small class="flip" />
        </button>
      </div>

      <section :key="current.key" class="card stack group" :data-test="`group-${current.key}`">
        <div class="row wrap head">
          <strong>{{
            t(
              'fix.duplicates.groupTitle',
              { n: formatNumber(current.listings.length, locale) },
              current.listings.length,
            )
          }}</strong>
        </div>
        <div class="row wrap evidence" data-test="reasons">
          <span v-for="reason in reasons(current)" :key="reason" class="badge badge-sea"
            ><AppIcon name="check" small />{{ reason }}</span
          >
        </div>

        <div class="tiles">
          <article
            v-for="listing in current.listings"
            :key="listing.id"
            :class="[
              'tile',
              { kept: isKept(current, listing), removed: isRemoved(current, listing) },
            ]"
            :data-test="`tile-${listing.id}`"
          >
            <ListingThumb :src="listing.photoUrls[0]" large />
            <div class="row wrap tags">
              <bdi v-if="listing.ref" class="ref ltr">{{ listing.ref }}</bdi>
              <span
                v-if="verdict(current, listing)"
                :class="['badge', verdict(current, listing) === 'keep' ? 'badge-ok' : 'badge-bad']"
                data-test="tile-status"
              >
                {{
                  verdict(current, listing) === 'keep'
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
              :class="['price', 'num', { diff: priceDiffers(current) }]"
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
                <dd :class="{ diff: differs(current, fact.name) }">
                  <bdi>{{ fact.value }}</bdi>
                </dd>
              </template>
            </dl>
            <p class="muted small">
              {{
                t('fix.duplicates.firstSeen', {
                  when: formatDateTime(listing.firstSeenAt, locale),
                })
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
              v-if="
                auth.canReview && current.status === 'open' && picked[current.key] !== listing.id &&
                (!current.allowedKeepIds || current.allowedKeepIds.includes(listing.id))
              "
              type="button"
              class="btn"
              :disabled="busy === current.key"
              :data-test="`keep-${listing.id}`"
              @click="pick(current, listing)"
            >
              <AppIcon name="check" small />{{ t('fix.duplicates.keep') }}
            </button>
          </article>
        </div>

        <p v-if="groupErrors[current.key]" class="error-text" role="alert">
          {{ t(groupErrors[current.key]!) }}
        </p>
        <div class="row wrap actions">
          <template v-if="current.status === 'open'">
            <span class="muted small spacer">{{ t(current.exported ? 'fix.duplicates.finishExported' : 'fix.duplicates.keepHint') }}</span>
            <button
              v-if="auth.canReview && !current.exported"
              type="button"
              class="btn"
              :disabled="busy === current.key"
              data-test="not-duplicates"
              @click="notDuplicates(current)"
            >
              {{ t('fix.duplicates.notDuplicates') }}
            </button>
            <button
              v-if="auth.canReview"
              type="button"
              class="btn btn-primary"
              :disabled="busy === current.key || !picked[current.key]"
              data-test="save-next"
              @click="save(current)"
            >
              {{ hasNext ? t('fix.duplicates.saveNext') : t('fix.duplicates.save') }}
            </button>
          </template>
          <template v-else>
            <span class="small spacer" data-test="decision">{{
              current.status === 'kept'
                ? t(current.exported ? 'fix.duplicates.keptExported' : 'fix.duplicates.keptDone', { n: current.listings.length - 1 })
                : t('fix.duplicates.notDuplicatesDone')
            }}</span>
            <span v-if="current.exported" class="badge badge-sea">{{
              t('fix.review.exported')
            }}</span>
            <button
              v-else-if="auth.canReview"
              type="button"
              class="btn"
              :disabled="busy === current.key"
              data-test="undo"
              @click="undo(current)"
            >
              {{ t('fix.review.undo') }}
            </button>
            <button v-if="hasNext" type="button" class="btn" data-test="next" @click="next">
              {{ t('fix.duplicates.next') }}<AppIcon name="arrow" small class="flip" />
            </button>
          </template>
        </div>
      </section>
    </template>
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

.pager {
  gap: 6px;
  align-items: center;
}

.evidence {
  gap: 6px;
}

.actions {
  gap: 6px;
  align-items: center;
}
</style>
