import '@fontsource-variable/plus-jakarta-sans'
import '@fontsource-variable/cairo'
import './assets/main.css'

import { createApp } from 'vue'
import { createPinia } from 'pinia'

import App from './App.vue'
import router from './router'
import { detectLocale, i18n, setLocale } from './i18n'
import { configureAuth } from './api/client'
import { useAuthStore } from './core/stores/auth'

setLocale(detectLocale())

const app = createApp(App)

app.use(createPinia())
app.use(i18n)

const auth = useAuthStore()
configureAuth({
  getToken: () => auth.accessToken,
  getAgencyId: () => auth.currentAgency?.id ?? null,
  onUnauthorized: () => {
    auth.signOut()
    void router.replace({
      name: 'sign-in',
      query: { redirect: router.currentRoute.value.fullPath },
    })
  },
})

app.use(router)

app.mount('#app')
