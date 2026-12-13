/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/template-helpers.d.ts" />
/// <reference types="../../../../../../.npm/_npx/2db181330ea4b15b/node_modules/@vue/language-core/types/props-fallback.d.ts" />
import { onMounted } from 'vue';
import { Button } from '@/components/ui/button';
import { Label } from '@/components/ui/label';
import { useConsent } from '@/composables/useConsent';
const { defineProps, } = {};
const props = defineProps();
const { isLoading, error, details, selectedScopes, submitUrl, fetchDetails, isRequired } = useConsent(props.consentId);
onMounted(fetchDetails);
const __VLS_ctx = {
    ...{},
    ...{},
    ...{},
};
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
    isLoading: {},
    error: {},
    details: {},
});
const __VLS_template = () => {
    const { isLoading, error, details } = __VLS_dotValueBindings();
    if (isLoading.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-muted-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-muted-foreground']} */ ;
    }
    else if (error.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-destructive" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-destructive']} */ ;
        (error.value.title);
    }
    else if (details.value) {
        __VLS_asFunctionalElement1(__VLS_intrinsics.form, __VLS_intrinsics.form)({
            method: "post",
            action: (__VLS_unwrap(submitUrl, {})[0]),
            ...{ class: "space-y-6" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-6']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.p, __VLS_intrinsics.p)({
            ...{ class: "text-sm text-card-foreground" },
        });
        /** @type {__VLS_StyleScopedClasses['text-sm']} */ ;
        /** @type {__VLS_StyleScopedClasses['text-card-foreground']} */ ;
        __VLS_asFunctionalElement1(__VLS_intrinsics.strong, __VLS_intrinsics.strong)({});
        (details.value.applicationName);
        __VLS_asFunctionalElement1(__VLS_intrinsics.ul, __VLS_intrinsics.ul)({
            ...{ class: "space-y-3" },
        });
        /** @type {__VLS_StyleScopedClasses['space-y-3']} */ ;
        const __VLS_0 = __VLS_tryAsConstant((details.value.scopes));
        for (const [scope] of __VLS_vFor(__VLS_nonNull(__VLS_0))) {
            __VLS_asFunctionalElement1(__VLS_intrinsics.li, __VLS_intrinsics.li)({
                key: (scope.name),
                ...{ class: "flex items-start gap-3" },
            });
            /** @type {__VLS_StyleScopedClasses['flex']} */ ;
            /** @type {__VLS_StyleScopedClasses['items-start']} */ ;
            /** @type {__VLS_StyleScopedClasses['gap-3']} */ ;
            __VLS_asFunctionalElement1(__VLS_intrinsics.input)({
                id: (`scope-${scope.name}`),
                type: "checkbox",
                name: "scope",
                value: (scope.name),
                disabled: (__VLS_unwrap(isRequired, {})[0](scope.name)),
                ...{ class: "mt-1 size-4 accent-primary" },
            });
            (__VLS_unwrap(selectedScopes, {})[0]);
            /** @type {__VLS_StyleScopedClasses['mt-1']} */ ;
            /** @type {__VLS_StyleScopedClasses['size-4']} */ ;
            /** @type {__VLS_StyleScopedClasses['accent-primary']} */ ;
            if (__VLS_unwrap(isRequired, {})[0](scope.name)) {
                __VLS_asFunctionalElement1(__VLS_intrinsics.input)({
                    type: "hidden",
                    name: "scope",
                    value: (scope.name),
                });
            }
            let __VLS_1;
            /** @ts-ignore @type { | typeof Label | typeof Label} */
            Label;
            // @ts-ignore
            const __VLS_2 = __VLS_asFunctionalComponent1(__VLS_1, new {}({
                // @ts-ignore
                for: (`scope-${scope.name}`),
            }));
            const __VLS_3 = __VLS_2({
                for: (`scope-${scope.name}`),
            }, ...__VLS_functionalComponentArgsRest(__VLS_2));
            var __VLS_4;
            const { default: __VLS_6 } = __VLS_nonNull(__VLS_4.slots);
            (scope.description);
            // @ts-ignore
            [isLoading, error, error, details, details, details, submitUrl, isRequired, isRequired, selectedScopes,];
            // @ts-ignore
            [];
        }
        __VLS_asFunctionalElement1(__VLS_intrinsics.div, __VLS_intrinsics.div)({
            ...{ class: "flex gap-3" },
        });
        /** @type {__VLS_StyleScopedClasses['flex']} */ ;
        /** @type {__VLS_StyleScopedClasses['gap-3']} */ ;
        let __VLS_7;
        /** @ts-ignore @type { | typeof Button | typeof Button} */
        Button;
        // @ts-ignore
        const __VLS_8 = __VLS_asFunctionalComponent1(__VLS_7, new {}({
            // @ts-ignore
            type: "submit",
            // @ts-ignore
            name: "decision",
            // @ts-ignore
            value: "deny",
            // @ts-ignore
            variant: "outline",
            // @ts-ignore
            ...{ class: "flex-1" },
        }));
        const __VLS_9 = __VLS_8({
            type: "submit",
            name: "decision",
            value: "deny",
            variant: "outline",
            ...{ class: "flex-1" },
        }, ...__VLS_functionalComponentArgsRest(__VLS_8));
        /** @type {__VLS_StyleScopedClasses['flex-1']} */ ;
        var __VLS_10;
        const { default: __VLS_12 } = __VLS_nonNull(__VLS_10.slots);
        // @ts-ignore
        [];
        let __VLS_13;
        /** @ts-ignore @type { | typeof Button | typeof Button} */
        Button;
        // @ts-ignore
        const __VLS_14 = __VLS_asFunctionalComponent1(__VLS_13, new {}({
            // @ts-ignore
            type: "submit",
            // @ts-ignore
            name: "decision",
            // @ts-ignore
            value: "approve",
            // @ts-ignore
            ...{ class: "flex-1" },
        }));
        const __VLS_15 = __VLS_14({
            type: "submit",
            name: "decision",
            value: "approve",
            ...{ class: "flex-1" },
        }, ...__VLS_functionalComponentArgsRest(__VLS_14));
        /** @type {__VLS_StyleScopedClasses['flex-1']} */ ;
        var __VLS_16;
        const { default: __VLS_18 } = __VLS_nonNull(__VLS_16.slots);
        // @ts-ignore
        [];
    }
    // @ts-ignore
    [];
    return {};
};
void [__VLS_template];
const __VLS_export = (await import('vue')).defineComponent({
    __typeProps: {},
});
export default {};
