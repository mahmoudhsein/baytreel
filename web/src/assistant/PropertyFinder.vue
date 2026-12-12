<script setup lang="ts">
import { ref } from 'vue'
import { useI18n } from 'vue-i18n'
import { findProperties, type PropertyMatch, type PropertyQuery } from '@/api/assistant'
import { errorMessageKey, fieldErrorKeys } from '@/api/errors'
import ListingThumb from '@/core/listings/ListingThumb.vue'
import { formatNumber, formatUsd } from '@/core/format'

/** "Find properties" (docs/assistant-plan.md, step 2): what the agency has that fits what the lead asked for. */
const { t, locale } = useI18n()

const form = ref({ dealType: '', category: '', area: '', maxPrice: '', bedrooms: '' })
const matches = ref<PropertyMatch[] | null>(null)
const busy = ref(false)
const errorKey = ref<string | null>(null)
const fieldErrors = ref<Record<string, string>>({})

async function find() {
  busy.value = true
  errorKey.value = null
  fieldErrors.value = {}
  const f = form.value
  const query: PropertyQuery = {}
  if (f.dealType) query.dealType = f.dealType as 'sale' | 'rent'
  if (f.category.trim()) query.category = f.category.trim()
  if (f.area.trim()) query.area = f.area.trim()
  if (f.maxPrice !== '') query.maxPrice = Number(f.maxPrice)
  if (f.bedrooms !== '') query.bedrooms = Number(f.bedrooms)
  try {
    matches.value = (await findProperties(query)).matches
  } catch (e) {
    matches.value = null
    fieldErrors.value = fieldErrorKeys(e)
    if (!Object.keys(fieldErrors.value).length) errorKey.value = errorMessageKey(e)
  } finally {
    busy.value = false
  }
}

function price(m: PropertyMatch): string {
  if (m.priceAmount === null) return t('assistant.find.noPrice')
  const amount = formatUsd(m.priceAmount, locale.value, 0)
  return m.pricePeriod === 'monthly' ? t('assistant.find.perMonth', { amount }) : amount
}
</script>

<template>
  <form class="card finder" data-test="finder" @submit.prevent="find">
    <h3>{{ t('assistant.find.title') }}</h3>
    <div class="row">
      <div class="field">
        <label for="f-deal">{{ t('assistant.find.deal') }}</label>
        <select id="f-deal" v-model="form.dealType" class="input" data-test="find-deal">
          <option value="">{{ t('assistant.find.any') }}</option>
          <option value="sale">{{ t('assistant.find.sale') }}</option>
          <option value="rent">{{ t('assistant.find.rent') }}</option>
        </select>
      </div>
      <div class="field">
        <label for="f-category">{{ t('assistant.find.category') }}</label>
        <input id="f-category" v-model="form.category" class="input" :placeholder="t('assistant.find.categoryHint')" autocomplete="off" />
      </div>
      <div class="field">
        <label for="f-area">{{ t('assistant.find.area') }}</label>
        <input id="f-area" v-model="form.area" class="input" data-test="find-area" autocomplete="off" />
      </div>
      <div class="field">
        <label for="f-price">{{ t('assistant.find.maxPrice') }}</label>
        <input id="f-price" v-model="form.maxPrice" class="input" type="number" min="0" inputmode="numeric" dir="ltr" data-test="find-price" />
        <p v-if="fieldErrors.maxPrice" class="error">{{ t(fieldErrors.maxPrice) }}</p>
      </div>
      <div class="field">
        <label for="f-beds">{{ t('assistant.find.bedrooms') }}</label>
        <input id="f-beds" v-model="form.bedrooms" class="input" type="number" min="0" max="50" inputmode="numeric" dir="ltr" />
        <p v-if="fieldErrors.bedrooms" class="error">{{ t(fieldErrors.bedrooms) }}</p>
      </div>
    </div>
    <button type="submit" class="btn btn-primary" :disabled="busy" data-test="find-submit">{{ t('assistant.find.submit') }}</button>
    <p v-if="errorKey" class="error" role="alert">{{ t(errorKey) }}</p>

    <template v-if="matches">
      <ul v-if="matches.length" class="matches" data-test="find-results">
        <li v-for="m in matches" :key="m.id" class="match" :data-test="`match-${m.ref}`">
          <ListingThumb :src="m.photoUrl ?? undefined" />
          <span class="text">
            <b dir="auto">{{ m.title ?? m.ref }}</b>
            <span class="muted small">
              {{ price(m) }}<template v-if="m.location"> · {{ m.location }}</template>
              <template v-if="m.bedrooms !== null"> · {{ t('assistant.find.beds', { n: formatNumber(m.bedrooms, locale) }) }}</template>
            </span>
            <span class="muted small">
              <bdi v-if="m.ref" dir="ltr">{{ m.ref }}</bdi>
              <template v-if="m.listingUrl"> · <a :href="m.listingUrl" target="_blank" rel="noopener noreferrer">{{ t('assistant.find.open') }}</a></template>
            </span>
          </span>
        </li>
      </ul>
      <p v-else class="muted" data-test="find-empty">{{ t('assistant.find.none') }}</p>
    </template>
  </form>
</template>

<style scoped>
.finder {
  display: flex;
  flex-direction: column;
  gap: 12px;
}

.finder h3 {
  margin: 0;
}

.row {
  display: grid;
  grid-template-columns: repeat(auto-fit, minmax(150px, 1fr));
  gap: 12px;
}

.matches {
  display: flex;
  flex-direction: column;
  gap: 8px;
  margin: 0;
  padding: 0;
  list-style: none;
}

.match {
  display: flex;
  align-items: center;
  gap: 12px;
}

.text {
  display: flex;
  flex-direction: column;
  min-inline-size: 0;
}

.small {
  font-size: 13px;
}
</style>
