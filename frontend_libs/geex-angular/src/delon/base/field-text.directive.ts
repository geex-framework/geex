import { Directive, type DoCheck, inject, input } from "@angular/core";
import { SFComponent } from "@delon/form";
import { ALAIN_I18N_TOKEN, type AlainI18NService } from "@delon/theme";
import { escape } from "lodash-es";
import { take } from "rxjs";

export interface GeexFieldText {
  readonly title: string;
  readonly placeholder?: string;
  readonly description?: string;
}

// SF rebuilds from formData on a language event. Keep Delon's locale validation
// active, and let this form's text input update its mounted widgets instead.
function formLocale(): AlainI18NService {
  const app = inject(ALAIN_I18N_TOKEN, { skipSelf: true });
  return {
    change: app.change.pipe(take(0)),
    get defaultLang() { return app.defaultLang; },
    get currentLang() { return app.currentLang; },
    getLangs: () => app.getLangs(),
    use: (lang, data) => app.use(lang, data),
    fanyi: (key, params) => app.fanyi(key, params),
  };
}

type FieldTexts = Readonly<Record<string, GeexFieldText>>;

@Directive({
  standalone: true,
  selector: "sf[geexFieldText]",
  providers: [{ provide: ALAIN_I18N_TOKEN, useFactory: formLocale }],
})
export class GeexFieldTextDirective implements DoCheck {
  private readonly sf = inject(SFComponent);
  readonly geexFieldText = input.required<FieldTexts>();
  private applied?: FieldTexts;
  private root?: SFComponent["rootProperty"];

  ngDoCheck(): void {
    const labels = this.geexFieldText();
    const root = this.sf.rootProperty;
    if (!root || (this.root === root && this.applied === labels)) return;
    this.root = root;
    this.applied = labels;
    for (const [name, text] of Object.entries(labels)) {
      const field = this.sf.getProperty("/" + name);
      if (!field) continue;
      field.schema.title = text.title;
      if ("placeholder" in text) field.ui.placeholder = text.placeholder;
      if ("description" in text) {
        field.schema.description = text.description;
        // Delon 20 renders a separate HTML value in sf-item-wrap. Our contract is plain text.
        field.ui["_description"] = escape(text.description);
      }
      // Reformat visible messages against the new locale without running
      // validators or exposing errors on untouched controls.
      if (field.widget?.showError && field.errors?.length) field.setErrors(field.errors);
      field.widget?.detectChanges(true);
    }
  }
}
