/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { computed, onMounted } from 'vue';
import { useRoute, useRouter } from 'vue-router';
import { Button } from '@/components/ui/button';
import { useVerification } from '@/composables/useVerification';
const route = useRoute();
const router = useRouter();
const { isVerifying, error, result, verifyEmail } = useVerification();
const pendingReturnUrl = computed(() => {
    if (typeof route.query.returnUrl === 'string' && route.query.returnUrl.length > 0) {
        return route.query.returnUrl;
    }
    return sessionStorage.getItem('member.pendingReturnUrl');
});
function goToLogin() {
    const target = pendingReturnUrl.value;
    sessionStorage.removeItem('member.pendingReturnUrl');
    if (target) {
        router.push({ path: '/login', query: { returnUrl: target } });
    }
    else {
        router.push('/login');
    }
}
onMounted(() => {
    const token = route.query.token;
    if (typeof token === 'string' && token.length > 0) {
        verifyEmail(token);
    }
});
const __VLS_ctx = {};
let __VLS_components;
let __VLS_intrinsics;
let __VLS_directives;
void __VLS_ctx, __VLS_components, __VLS_intrinsics, __VLS_directives;
void {};
void {};
void {};
void {};
void {};
void {};
const __VLS_dotValueBindings = () => ({
    isVerifying: {},
    result: {},
    error: {},
});
const __VLS_template = () => {
    const { isVerifying, result, error } = __VLS_dotValueBindings();
    __VLS_asFunctionalElement1(__VLS_intrinsics.h1, __VLS_intrinsics.h1)({
        ...{ class: "text-2xl font-semibold text-card-foreground" },
    });
    /** @type {__VLS_StyleScopedClasses['text-2xl']} */ ;
    /** @type {__VLS_StyleScopedClasses['font-semibold']} */ ;
    /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
    if (isVerifying.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "mt-4 text-muted-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['mt-4']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
    }
    else if (result.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "mt-4 space-y-2" },
        });
        /** @type {__VLS_StyleScopedClasses['mt-4']} */ ;
        /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-card-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
        (result.value.message);
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-muted-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
        (result.value.status);
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "pt-2" },
        });
        /** @type {__VLS_StyleScopedClasses['pt-2']} */ ;
        let __VLS_0;
        /** @ts-ignore @type { | typeof Button | typeof Button} */
        Button;
        // @ts-ignore
        const __VLS_1 = __VLS_asFunctionalComponent1(__VLS_0, new {}({
            // @ts-ignore
            ...{ 'onClick': {} },
            // @ts-ignore
            type: "button",
            // @ts-ignore
            ...{ class: "w-full" },
        }));
        const __VLS_2 = __VLS_1({
            ...{ 'onClick': {} },
            type: "button",
            ...{ class: "w-full" },
        }, ...__VLS_functionalComponentArgsRest(__VLS_1));
        let __VLS_5;
        const __VLS_6 = {
            /** @type {typeof __VLS_5.click} */
            onClick: (goToLogin),
        };
        void __VLS_6;
        /** @type {__VLS_StyleScopedClasses['w-full']} */ ;
        var __VLS_3;
        var __VLS_4;
        const { default: __VLS_7 } = __VLS_nonNull(__VLS_3.slots);
        // @ts-ignore
        [isVerifying, result, result, result,];
    }
    else if (error.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "mt-4 space-y-2" },
        });
        /** @type {__VLS_StyleScopedClasses['mt-4']} */ ;
        /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-destructive" },
        });
        /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
        (error.value.title);
    }
    else {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "mt-4 text-muted-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['mt-4']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
    }
    // @ts-ignore
    [error, error,];
    return {};
};
void [__VLS_template];
const __VLS_export = (await import('vue')).defineComponent({});
export default {};
