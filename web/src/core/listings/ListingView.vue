<script setup lang="ts">
import { computed, ref, watch } from 'vue'
import { useRoute } from 'vue-router'
import { useI18n } from 'vue-i18n'
import {
  getListing,
  getListingFindings,
  getListingVersions,
  type Finding,
  type ListingDetail,
  type ListingVersion,
} from '@/api/listings'
import { errorMessageKey } from '@/api/errors'
import AppIcon from '@/core/components/AppIcon.vue'
import BackLink from '@/core/components/BackLink.vue'
import { factNames } from './listingFacts'
import { formatDateTime } from '@/core/format'
import { fieldLabel, findingMessage, kindBadge } from './findings'
import { formatPrice } from './price'

const { t, te, locale } = useI18n()
const route = useRoute()

const MAX_PHOTOS = 6

const listing = ref<ListingDetail | null>(null)
const findings = ref<Finding[]>([])
const versions = ref<ListingVersion[]>([])
const loading = ref(true)
const errorKey = ref<string | null>(null)

async function load(id: string) {
  loading.value = true
  errorKey.value = null
  try {
    ;[listing.value, findings.value, versions.value] = await Promise.all([
      getListing(id),
      getListingFindings(id),
      getListingVersions(id),
    ])
  } catch (error) {
    listing.value = null
    errorKey.value = errorMessageKey(error)
  } finally {
    loading.value = false
  }
}

watch(
  () => String(route.params.id),
  (id) => void load(id),
  { immediate: true },
)

function valueText(name: string, value: unknown): string {
  if (value === null || value === undefined || value === '') return ''
  const key = `listings.values.${name}.${String(value)}`
  if (te(key)) return t(key)
  if (name === 'size_sqm' || name === 'land_sqm') return t('listings.sqm', { n: value })
  return String(value)
}

const facts = computed(() => {
  const attributes = listing.value?.attributes ?? {}
  const names = factNames(attributes, listing.value?.category ?? null)
  return names.map((name) => ({
    name,
    label: fieldLabel(name, t, te),
    value: valueText(name, attributes[name]),
  }))
})

const price = computed(() =>
  listing.value
    ? formatPrice(
        listing.value.priceAmount,
        listing.value.priceCurrency,
        listing.value.pricePeriod,
        locale.value,
        t,
      )
    : '',
)

const websiteUrl = computed(() => listing.value?.sources.find((s) => s.url)?.url ?? null)

function versionText(version: ListingVersion): string {
  if (!version.before) return t('listings.history.firstSeen')
  if (version.changedFields.length === 1 && version.changedFields[0] === 'status') {
    const status = String(version.after.status ?? '')
    return t('listings.history.status', {
      status: te(`listings.status.${status}`) ? t(`listings.status.${status}`) : status,
    })
  }
  const fields = version.changedFields.map((f) => fieldLabel(f, t, te))
  return t('listings.history.changed', { fields: fields.join(t('findings.listSeparator')) })
}
</script>

<template>
  <p v-if="loading && !listing" class="muted">{{ t('admin.loading') }}</p>
  <p v-else-if="errorKey" class="banner banner-bad" role="alert">{{ t(errorKey) }}</p>
  <div v-else-if="listing" class="stack">
    <BackLink :to="{ name: 'listings' }" :label="t('nav.listings')" />
    <div class="layout">
      <div class="stack">
        <div v-if="listing.photoUrls.length" class="photos" data-test="photos">
          <img
            v-for="(url, i) in listing.photoUrls.slice(0, MAX_PHOTOS)"
            :key="url"
            :src="url"
            :alt="t('listings.photoN', { n: i + 1 })"
            loading="lazy"
            referrerpolicy="no-referrer"
          />
        </div>

        <div class="card stack">
          <div class="row wrap">
            <span v-if="listing.dealType" class="badge badge-sea">{{
              t(`listings.deal.${listing.dealType}`)
            }}</span>
            <span
              :class="['badge', listing.status === 'active' ? 'badge-ok' : 'badge-amber']"
              data-test="status"
              >{{ t(`listings.status.${listing.status}`) }}</span
            >
            <bdi v-if="listing.ref" class="ref ltr" data-test="ref">{{ listing.ref }}</bdi>
            <span class="spacer"></span>
            <bdi v-if="price" class="price num" data-test="price">{{ price }}</bdi>
          </div>
          <h2 class="title" dir="auto">{{ listing.title || t('listings.untitled') }}</h2>
          <p v-if="listing.location" class="muted small location">{{ listing.location }}</p>
          <dl class="facts" data-test="facts">
            <div v-for="fact in facts" :key="fact.name" :class="{ 'is-empty': !fact.value }">
              <dt>{{ fact.label }}</dt>
              <dd>{{ fact.value || t('listings.emptyValue') }}</dd>
            </div>
          </dl>
        </div>

        <div v-if="listing.description" class="card">
          <h2>{{ t('listings.description') }}</h2>
          <p class="description" dir="auto">{{ listing.description }}</p>
          <p class="hint">{{ t('listings.descriptionSource') }}</p>
        </div>
      </div>

      <div class="stack">
        <div class="card" data-test="findings">
          <h2>
            <AppIcon name="alert" />{{ t('listings.openFindings') }}
            <span v-if="findings.length" class="badge badge-bad">{{ findings.length }}</span>
          </h2>
          <p v-if="!findings.length" class="muted small" data-test="no-findings">
            {{ t('listings.noFindings') }}
          </p>
          <ul v-else class="plain-list">
            <li v-for="finding in findings" :key="finding.id" class="finding">
              <span>{{ findingMessage(finding, t, te) }}</span>
              <span class="row wrap tags">
                <span :class="['badge', kindBadge[finding.kind]]">{{
                  t(`findings.kinds.${finding.kind}`)
                }}</span>
                <span class="badge">{{ t(`findings.severities.${finding.severity}`) }}</span>
              </span>
              <span v-if="finding.suggestedValue" class="small suggestion">
                {{ t('findings.suggested') }}:
                <bdi dir="auto">{{ finding.suggestedValue }}</bdi>
              </span>
            </li>
          </ul>
          <p class="hint">{{ t('listings.findingsHint') }}</p>
        </div>

        <div class="card" data-test="history">
          <h2><AppIcon name="clock" />{{ t('listings.history.title') }}</h2>
          <ol class="plain-list timeline">
            <li v-for="version in versions" :key="version.id">
              <span>{{ versionText(version) }}</span>
              <span class="muted small"
                >{{ t(`listings.actors.${version.actorType}`) }} ·
                {{ formatDateTime(version.changedAt, locale) }}</span
              >
            </li>
          </ol>
        </div>

        <div class="card" data-test="sources">
          <h2><AppIcon name="link" />{{ t('listings.sources') }}</h2>
          <ul class="plain-list">
            <li v-for="source in listing.sources" :key="source.sourceId" class="source">
              <span class="row">
                <span class="spacer">{{ source.sourceName }}</span>
                <a v-if="source.url" :href="source.url" target="_blank" rel="noopener noreferrer">{{
                  t('listings.openPage')
                }}</a>
              </span>
              <span class="muted small"
                >{{ t('listings.lastSeen') }}: {{ formatDateTime(source.lastSeenAt, locale) }}</span
              >
            </li>
          </ul>
          <a
            v-if="websiteUrl"
            :href="websiteUrl"
            class="btn btn-small btn-block view-site"
            target="_blank"
            rel="noopener noreferrer"
            data-test="view-on-site"
            ><AppIcon name="link" small />{{ t('listings.viewOnWebsite') }}</a
          >
        </div>
      </div>
    </div>
  </div>
</template>

<style scoped>
.layout {
  display: grid;
  gap: 14px;
}

@media (min-width: 1040px) {
  .layout {
    grid-template-columns: minmax(0, 1.6fr) minmax(0, 1fr);
    align-items: start;
  }
}

.photos {
  display: grid;
  grid-auto-columns: minmax(70%, 1fr);
  grid-auto-flow: column;
  gap: 8px;
  overflow-x: auto;
  scroll-snap-type: x mandatory;
}

@media (min-width: 620px) {
  .photos {
    grid-auto-columns: minmax(32%, 1fr);
  }
}

.photos img {
  inline-size: 100%;
  aspect-ratio: 4 / 3;
  border-radius: var(--radius-sm);
  background: var(--line2);
  object-fit: cover;
  scroll-snap-align: start;
}

.ref {
  color: var(--soft);
  font-size: 14px;
  font-weight: 600;
}

.price {
  font-size: 20px;
  font-weight: 600;
}

.title {
  font-size: 18px;
}

.location {
  margin: -8px 0 0;
}

.facts {
  display: grid;
  grid-template-columns: repeat(auto-fill, minmax(8.5rem, 1fr));
  gap: 10px 14px;
  margin: 0;
}

.facts div {
  display: flex;
  flex-direction: column;
}

.facts dt {
  color: var(--soft);
  font-size: 13px;
}

.facts dd {
  margin: 0;
  font-weight: 600;
}

.facts .is-empty dd {
  color: var(--coral);
  font-weight: 500;
}

.description {
  margin: 0;
  white-space: pre-line;
}

.plain-list {
  display: grid;
  gap: 12px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.finding,
.source,
.timeline li {
  display: flex;
  flex-direction: column;
  gap: 4px;
}

.finding {
  padding-block-end: 10px;
  border-block-end: 1px solid var(--line2);
}

.tags {
  gap: 6px;
}

.suggestion {
  color: var(--ok);
}

.timeline li {
  padding-inline-start: 14px;
  border-inline-start: 2px solid var(--line);
}

.view-site {
  margin-block-start: 12px;
}

.hint {
  margin-block-start: 10px;
}
</style>
