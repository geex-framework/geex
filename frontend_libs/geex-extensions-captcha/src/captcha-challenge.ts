import { computed, DestroyRef, inject, signal } from "@angular/core";
import { takeUntilDestroyed } from "@angular/core/rxjs-interop";
import { geex, GeexMutation } from "@geexcode/geex-angular";
import { catchError, distinctUntilChanged, map, type Observable, of, startWith, Subject, switchMap, timer } from "rxjs";
import { type Captcha, CaptchaProvider, CaptchaPurpose } from "./captcha.types";

/** Each identifier change invalidates the displayed challenge before the next request starts. */
export class PasswordLoginCaptcha {
  private readonly refresh = new Subject<void>();
  private readonly challenge = signal<Captcha | null>(null);
  readonly key = computed(() => this.challenge()?.key);
  readonly image = computed(() => {
    const data = this.challenge()?.imageBase64;
    return data ? `data:image/png;base64,${data}` : undefined;
  });
  readonly loading = signal(false);

  constructor(identifier: Observable<string | null>, clearCode: () => void) {
    identifier.pipe(
      map(value => value?.trim() ?? ""),
      distinctUntilChanged(),
      switchMap(userIdentifier => this.refresh.pipe(
        startWith(null),
        switchMap(trigger => {
          this.challenge.set(null);
          clearCode();
          this.loading.set(!!userIdentifier);
          if (!userIdentifier) return of<Captcha | null>(null);
          return timer(trigger === null ? 250 : 0).pipe(
            switchMap(() => geex.captcha.generateCaptcha({
              captchaProvider: CaptchaProvider.Image, purpose: CaptchaPurpose.PasswordLogin, userIdentifier,
            })),
            catchError(() => of(null)),
          );
        }),
      )),
      takeUntilDestroyed(),
    ).subscribe(value => {
      this.challenge.set(value?.imageBase64 ? value : null);
      this.loading.set(false);
    });
  }

  reload(): void {
    this.refresh.next();
  }
}

export class SmsCaptcha {
  static readonly phonePattern = /^1[3-9][0-9]{9}$/;

  private readonly destroyRef = inject(DestroyRef);
  private readonly send = new GeexMutation();
  private timer?: ReturnType<typeof setInterval>;
  private revision = 0;
  readonly pending = this.send.pending;
  readonly remaining = signal(0);
  readonly key = signal<string | undefined>(undefined);

  constructor(
    private readonly purpose: CaptchaPurpose.Register | CaptchaPurpose.RegisterAndLinkLogin,
    phoneChanges: Observable<string | null>,
    private readonly clearCode: () => void,
  ) {
    phoneChanges.pipe(distinctUntilChanged(), takeUntilDestroyed()).subscribe(() => this.reset());
    this.destroyRef.onDestroy(() => clearInterval(this.timer));
  }

  private reset(): void {
    ++this.revision;
    clearInterval(this.timer);
    this.remaining.set(0);
    this.key.set(undefined);
    this.clearCode();
  }

  async request(phoneNumber: string): Promise<void> {
    if (!phoneNumber || this.pending() || this.remaining()) return;
    const revision = this.revision;
    const captcha = await this.send.run(
      () => geex.captcha.generateCaptcha({
        captchaProvider: CaptchaProvider.Sms, purpose: this.purpose, smsCaptchaPhoneNumber: phoneNumber,
      }),
      value => !!value.key,
    );
    if (!captcha || this.destroyRef.destroyed || revision !== this.revision) return;
    this.reset();
    this.key.set(captcha.key);
    const until = Date.now() + 60_000;
    this.remaining.set(60);
    this.timer = setInterval(() => {
      this.remaining.set(Math.max(0, Math.ceil((until - Date.now()) / 1000)));
      if (!this.remaining()) clearInterval(this.timer);
    }, 1000);
  }
}
