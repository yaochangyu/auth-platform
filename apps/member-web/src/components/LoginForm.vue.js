/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { reactive, watch } from 'vue';
import { useRoute } from 'vue-router';
import { Button } from '@/components/ui/button';
import { Input } from '@/components/ui/input';
import { Label } from '@/components/ui/label';
import { useAuth } from '@/composables/useAuth';
import { useCountdown } from '@/composables/useCountdown';
const form = reactive({
    email: '',
    password: '',
});
const route = useRoute();
const { isSubmitting, error, loginAndRedirect } = useAuth();
const countdown = useCountdown();
// 模板只會自動解包頂層的 ref；直接寫 countdown.isRunning 會拿到 ComputedRef 物件（恆為真值），登入按鈕會永遠停用。
const { isRunning, label } = countdown;
watch(error, (value) => {
    if (value?.status === 423 && value.lockoutEndAt) {
        countdown.start(value.lockoutEndAt);
    }
    else {
        countdown.stop();
    }
});
watch(countdown.isRunning, (running) => {
    if (!running && error.value?.status === 423) {
        error.value = null;
    }
});
function onSubmit() {
    loginAndRedirect({ email: form.email, password: form.password });
}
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
void {};
void {};
void {};
void {};
void {};
void {};
const __VLS_dotValueBindings = () => ({
    form: {},
    error: {},
    isRunning: {},
    isSubmitting: {},
    route: {},
});
const __VLS_template = () => {
    const { form, error, isRunning, isSubmitting, route } = __VLS_dotValueBindings();
    __VLS_asFunctionalElement1(__VLS_intrinsics.form, __VLS_intrinsics.form)({
        ...{ onSubmit: (onSubmit) },
        ...{ class: "space-y-4" },
    });
    /** @type {__VLS_StyleScopedClasses['space-y-4']} */ ;
    __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
        ...{ class: "space-y-2" },
    });
    /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
    let __VLS_0;
    /** @ts-ignore @type { | typeof Label | typeof Label} */
    Label;
    // @ts-ignore
    const __VLS_1 = __VLS_asFunctionalComponent1(__VLS_0, new {}({
        // @ts-ignore
        for: "email",
    }));
    const __VLS_2 = __VLS_1({
        for: "email",
    }, ...__VLS_functionalComponentArgsRest(__VLS_1));
    var __VLS_3;
    const { default: __VLS_5 } = __VLS_nonNull(__VLS_3.slots);
    let __VLS_6;
    /** @ts-ignore @type { | typeof Input} */
    Input;
    // @ts-ignore
    const __VLS_7 = __VLS_asFunctionalComponent1(__VLS_6, new {}({
        // @ts-ignore
        id: "email",
        // @ts-ignore
        modelValue: (form.value.email),
        // @ts-ignore
        type: "text",
        // @ts-ignore
        required: true,
    }));
    const __VLS_8 = __VLS_7({
        id: "email",
        modelValue: (form.value.email),
        type: "text",
        required: true,
    }, ...__VLS_functionalComponentArgsRest(__VLS_7));
    __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
        ...{ class: "space-y-2" },
    });
    /** @type {__VLS_StyleScopedClasses['space-y-2']} */ ;
    let __VLS_11;
    /** @ts-ignore @type { | typeof Label | typeof Label} */
    Label;
    // @ts-ignore
    const __VLS_12 = __VLS_asFunctionalComponent1(__VLS_11, new {}({
        // @ts-ignore
        for: "password",
    }));
    const __VLS_13 = __VLS_12({
        for: "password",
    }, ...__VLS_functionalComponentArgsRest(__VLS_12));
    var __VLS_14;
    const { default: __VLS_16 } = __VLS_nonNull(__VLS_14.slots);
    // @ts-ignore
    [form,];
    let __VLS_17;
    /** @ts-ignore @type { | typeof Input} */
    Input;
    // @ts-ignore
    const __VLS_18 = __VLS_asFunctionalComponent1(__VLS_17, new {}({
        // @ts-ignore
        id: "password",
        // @ts-ignore
        modelValue: (form.value.password),
        // @ts-ignore
        type: "password",
        // @ts-ignore
        required: true,
    }));
    const __VLS_19 = __VLS_18({
        id: "password",
        modelValue: (form.value.password),
        type: "password",
        required: true,
    }, ...__VLS_functionalComponentArgsRest(__VLS_18));
    if (error.value?.status === 423) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "text-sm text-destructive" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({});
        (error.value.title);
        if (isRunning.value) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({});
            (__VLS_unwrap(label, {})[0]);
        }
    }
    else if (error.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-destructive" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
        (error.value.title);
    }
    let __VLS_22;
    /** @ts-ignore @type { | typeof Button | typeof Button} */
    Button;
    // @ts-ignore
    const __VLS_23 = __VLS_asFunctionalComponent1(__VLS_22, new {}({
        // @ts-ignore
        type: "submit",
        // @ts-ignore
        ...{ class: "w-full" },
        // @ts-ignore
        disabled: (isSubmitting.value || isRunning.value),
    }));
    const __VLS_24 = __VLS_23({
        type: "submit",
        ...{ class: "w-full" },
        disabled: (isSubmitting.value || isRunning.value),
    }, ...__VLS_functionalComponentArgsRest(__VLS_23));
    /** @type {__VLS_StyleScopedClasses['w-full']} */ ;
    var __VLS_25;
    const { default: __VLS_27 } = __VLS_nonNull(__VLS_25.slots);
    (isSubmitting.value ? '登入中...' : '登入');
    // @ts-ignore
    [form, error, error, error, error, isRunning, isRunning, label, isSubmitting, isSubmitting,];
    __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
        ...{ class: "flex justify-between text-sm text-muted-foreground" },
    });
    /** @type {__VLS_StyleScopedClasses['flex']} */ ;
    /** @type {__VLS_StyleScopedClasses['justify-between']} */ ;
    /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
    /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
    let __VLS_28;
    /** @ts-ignore @type { | typeof __VLS_components.RouterLink | typeof __VLS_components.RouterLink} */
    RouterLink;
    // @ts-ignore
    const __VLS_29 = __VLS_asFunctionalComponent1(__VLS_28, new {}({
        // @ts-ignore
        to: (route.value.query.returnUrl ? { path: '/register', query: { returnUrl: String(route.value.query.returnUrl) } } : '/register'),
        // @ts-ignore
        ...{ class: "hover:underline" },
    }));
    const __VLS_30 = __VLS_29({
        to: (route.value.query.returnUrl ? { path: '/register', query: { returnUrl: String(route.value.query.returnUrl) } } : '/register'),
        ...{ class: "hover:underline" },
    }, ...__VLS_functionalComponentArgsRest(__VLS_29));
    /** @type {__VLS_StyleScopedClasses['hover:underline']} */ ;
    var __VLS_31;
    const { default: __VLS_33 } = __VLS_nonNull(__VLS_31.slots);
    // @ts-ignore
    [route, route,];
    let __VLS_34;
    /** @ts-ignore @type { | typeof __VLS_components.RouterLink | typeof __VLS_components.RouterLink} */
    RouterLink;
    // @ts-ignore
    const __VLS_35 = __VLS_asFunctionalComponent1(__VLS_34, new {}({
        // @ts-ignore
        to: "/forgot-password",
        // @ts-ignore
        ...{ class: "hover:underline" },
    }));
    const __VLS_36 = __VLS_35({
        to: "/forgot-password",
        ...{ class: "hover:underline" },
    }, ...__VLS_functionalComponentArgsRest(__VLS_35));
    /** @type {__VLS_StyleScopedClasses['hover:underline']} */ ;
    var __VLS_37;
    const { default: __VLS_39 } = __VLS_nonNull(__VLS_37.slots);
    // @ts-ignore
    [];
    // @ts-ignore
    [];
    return {};
};
void [__VLS_template];
const __VLS_export = (await import('vue')).defineComponent({});
export default {};
