import { createPinia } from 'pinia'
import { createApp } from 'vue'
import './style.css'
import App from './App.vue'
import { installTwoFactorInterceptor } from './lib/installTwoFactorInterceptor'
import { router } from './router'

installTwoFactorInterceptor(router)
createApp(App).use(createPinia()).use(router).mount('#app')
