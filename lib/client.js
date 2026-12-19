// 划词翻译 — DSH Client 设置页（单文件、无需构建）。
window.__ModuleLoader__.load({
	id: "dsh-selection-translate",
	factory: (require) => {
		var module = { exports: {} };
		var exports = module.exports;
		Object.defineProperty(exports, Symbol.toStringTag, { value: "Module" });
		const React = require("react");
		const h = React.createElement;
		const PKG = "dsh-selection-translate";
		const NS = "localSelectionTranslate";
		const LOCALE_NS = "local-selection-translate";
		const SECTION_ID = "local-selection-translate";

		const ZH = {
			nav: "划词翻译",
			title: "划词翻译",
			intro: "在 Windows 桌面选中英文，用 DSH 的模型在选区旁流式翻译成中文。同一次 DSH 启动期间，多次翻译复用同一个普通会话；彻底退出 DSH 后再启动才会新建。会话优先放在默认工作区，未注册默认工作区时放在“未分组”。",
			status: "划词助手",
			running: "运行中，选中文字后会出现“翻译”按钮",
			starting: "正在启动或重新连接",
			disabled: "已在设置中停用",
			unsupported: "仅支持 Windows 版 DSH Desktop，当前环境不会启动划词助手",
			stopped: "已停止",
			error: "启动异常",
			refresh: "刷新状态",
			enabled: "启用划词翻译",
			enabledHint: "关闭后不监听鼠标，也不会显示翻译按钮和浮窗。",
			model: "翻译模型",
			modelHint: "可选覆盖当前翻译会话的模型，不会改动 DSH 的默认模型。",
			followDefault: "跟随 DSH 当前默认模型",
			defaultNow: "当前默认：{model}",
			noDefault: "尚未检测到默认模型",
			scope: "单次最多 {max} 个字符。仅支持英文翻译成中文，不读取图片或扫描版 PDF。",
			note: "关闭浮窗不会删除会话。要停止一次正在生成的翻译，直接关闭浮窗即可。",
			saved: "设置已保存",
			loading: "正在读取设置…",
			loadFailed: "读取设置失败：{message}",
			saveFailed: "保存失败：{message}"
		};

		const EN = {
			nav: "Selection translate",
			title: "Selection translate",
			intro: "Select English text anywhere on the Windows desktop and stream a Chinese translation beside it with a DSH model. During one DSH launch, translations reuse the same ordinary session; a new session is created only after a full restart. Sessions go to the default workspace, or Ungrouped when none is registered.",
			status: "Selection helper",
			running: "Running; a Translate button appears after you select text",
			starting: "Starting or reconnecting",
			disabled: "Disabled in settings",
			unsupported: "Windows DSH Desktop only; the helper is not started in this environment",
			stopped: "Stopped",
			error: "Startup problem",
			refresh: "Refresh status",
			enabled: "Enable selection translation",
			enabledHint: "When off, the mouse is not observed and no Translate button or popup appears.",
			model: "Translation model",
			modelHint: "Optionally override the model for the current translation session; never changes the DSH default model.",
			followDefault: "Follow the current DSH default model",
			defaultNow: "Current default: {model}",
			noDefault: "No default model detected",
			scope: "Up to {max} characters per request. English to Chinese only; images and scanned PDFs are not read.",
			note: "Closing a popup never deletes its session. Close a loading popup to stop that generation.",
			saved: "Settings saved",
			loading: "Loading settings…",
			loadFailed: "Could not load settings: {message}",
			saveFailed: "Could not save: {message}"
		};

		const CSS = `
.dst-section{max-width:780px;color:var(--dsw-alias-label-primary);display:flex;flex-direction:column;gap:14px;font-family:inherit}
.dst-head{display:flex;flex-direction:column;gap:4px}
.dst-title{margin:0;font-size:18px;font-weight:600;line-height:26px}
.dst-intro,.dst-hint,.dst-note{margin:0;color:var(--dsw-alias-label-secondary);font-size:13px;line-height:20px}
.dst-hint,.dst-note{font-size:12px;line-height:18px;color:var(--dsw-alias-label-tertiary)}
.dst-card{display:flex;flex-direction:column;gap:12px;border:1px solid var(--dsw-alias-border-l2);background:var(--dsw-alias-bg-layer-2);border-radius:12px;padding:14px}
.dst-row{display:flex;flex-direction:row;align-items:center;justify-content:space-between;gap:14px}
.dst-rowTop{align-items:flex-start}
.dst-col{display:flex;flex-direction:column;gap:3px;min-width:0;flex:1}
.dst-label{font-size:13px;font-weight:600;line-height:20px}
.dst-statusLine{display:flex;flex-direction:row;align-items:center;gap:8px;font-size:13px;line-height:20px}
.dst-dot{width:8px;height:8px;border-radius:999px;flex:none;background:var(--dsw-alias-label-tertiary)}
.dst-dot-ok{background:var(--dsw-alias-state-success-primary)}
.dst-dot-warn{background:var(--dsw-alias-state-warn-primary)}
.dst-dot-err{background:var(--dsw-alias-state-error-primary)}
.dst-error{margin:0;color:var(--dsw-alias-state-error-primary);font-size:12px;line-height:18px;overflow-wrap:anywhere}
.dst-ok{color:var(--dsw-alias-state-success-primary);font-size:12px;line-height:18px}
.dst-btn{appearance:none;font:inherit;cursor:pointer;color:var(--dsw-alias-label-primary);background:transparent;border:1px solid var(--dsw-alias-border-l2);border-radius:8px;padding:4px 10px;font-size:12px;line-height:18px;white-space:nowrap}
.dst-btn:hover:not(:disabled){background:var(--dsw-alias-interactive-bg-hover);border-color:var(--dsw-alias-label-dimmed)}
.dst-btn:disabled{opacity:.5;cursor:default}
.dst-btn:focus-visible,.dst-select:focus-visible,.dst-switch:focus-visible{outline:2px solid var(--dsw-alias-brand-primary);outline-offset:2px}
.dst-switch{appearance:none;padding:0;border:0;background:transparent;cursor:pointer;flex:none;line-height:0;border-radius:999px}
.dst-switchTrack{display:block;width:36px;height:20px;border-radius:999px;background:var(--dsw-alias-border-l2);position:relative;transition:background .15s ease}
.dst-switchOn .dst-switchTrack{background:var(--dsw-alias-brand-primary)}
.dst-switchThumb{position:absolute;top:2px;left:2px;width:16px;height:16px;border-radius:999px;background:var(--dsw-alias-bg-layer-1);box-shadow:0 1px 2px rgba(0,0,0,.2);transition:transform .15s ease}
.dst-switchOn .dst-switchThumb{transform:translateX(16px)}
.dst-switch:disabled{cursor:default;opacity:.55}
.dst-select{appearance:none;font:inherit;font-size:13px;line-height:20px;color:var(--dsw-alias-label-primary);background:var(--dsw-alias-bg-layer-1);border:1px solid var(--dsw-alias-border-l2);border-radius:8px;padding:5px 28px 5px 10px;min-width:240px;max-width:100%}
.dst-summary{display:flex;flex-direction:column;gap:6px}
.dst-modelRow{display:flex;flex-direction:column;align-items:stretch;gap:6px;min-width:0}
.dst-modelRow .dst-select{width:100%;min-width:0;box-sizing:border-box}
`;

		const REMOTE = (() => {
			const passthrough = () => ({ parse: (value) => value });
			const codec = (symbol) => ({ mode: "strict", typeSymbol: symbol, create: () => passthrough() });
			const descriptor = (method, params) => {
				const id = `${PKG}#${NS}/${method}`;
				return {
					id,
					service: NS,
					namespace: NS,
					method,
					invocation: { kind: "direct" },
					parameters: params.map((param) => {
						const name = typeof param === "string" ? param : param.name;
						const entry = { name, wire: name, source: "json", codec: codec(`${id}:${name}`) };
						if (typeof param === "object" && param.optional === true) entry.acceptsUndefined = true;
						return entry;
					}),
					result: codec(`${id}:result`)
				};
			};
			return {
				package: PKG,
				descriptors: [descriptor("state", []), descriptor("update", ["settings"])]
			};
		})();

		function unwrap(result) {
			if (result && result.ok === true) return result.value;
			const error = result && result.error;
			throw new Error((error && error.message) || "划词翻译设置服务调用失败");
		}

		function createRemote(context) {
			function call(method, args) {
				return Promise.resolve().then(() => {
					const namespace = context.get(`remote.${NS}`);
					if (namespace === undefined) throw new Error("划词翻译设置服务尚未就绪");
					return namespace[method].apply(namespace, args);
				}).then(unwrap);
			}
			return {
				state: () => call("state", []),
				update: (settings) => call("update", [settings])
			};
		}

		function modelKey(value) {
			return value ? JSON.stringify([value.provider, value.model]) : "__default__";
		}

		function helperView(state, t) {
			const helper = (state && state.helper) || {};
			const status = helper.status;
			if (status === "running") return { dot: "dst-dot-ok", text: t("running"), error: "" };
			if (status === "starting") return { dot: "dst-dot-warn", text: t("starting"), error: helper.lastError || "" };
			if (status === "disabled") return { dot: "", text: t("disabled"), error: "" };
			if (status === "unsupported") return { dot: "dst-dot-warn", text: t("unsupported"), error: helper.lastError || "" };
			if (status === "error") return { dot: "dst-dot-err", text: t("error"), error: helper.lastError || "" };
			return { dot: "", text: t("stopped"), error: helper.lastError || "" };
		}

		function SettingsSection(props) {
			const remote = props.remote;
			const t = props.t;
			const [data, setData] = React.useState(null);
			const [busy, setBusy] = React.useState(false);
			const [error, setError] = React.useState("");
			const [saved, setSaved] = React.useState(false);
			const alive = React.useRef(true);
			React.useEffect(() => () => { alive.current = false; }, []);

			const load = React.useCallback(() => {
				setError("");
				return remote.state().then((next) => {
					if (alive.current) setData(next);
				}).catch((err) => {
					if (alive.current) setError(t("loadFailed", { message: err.message || String(err) }));
				});
			}, [remote, t]);

			React.useEffect(() => { load(); }, [load]);
			React.useEffect(() => {
				if (!data || !data.helper || data.helper.status !== "starting") return undefined;
				const timer = setTimeout(() => {
					remote.state().then((next) => { if (alive.current) setData(next); }).catch(() => {});
				}, 700);
				return () => clearTimeout(timer);
			}, [data, remote]);

			const update = React.useCallback((patch) => {
				if (busy) return;
				setBusy(true);
				setError("");
				setSaved(false);
				remote.update(patch).then((next) => {
					if (!alive.current) return;
					setData(next);
					setSaved(true);
				}).catch((err) => {
					if (alive.current) setError(t("saveFailed", { message: err.message || String(err) }));
				}).finally(() => {
					if (alive.current) setBusy(false);
				});
			}, [busy, remote, t]);

			if (data === null) {
				return h("section", { className: "dst-section" },
					h("div", { className: "dst-head" }, h("h2", { className: "dst-title" }, t("title")), h("p", { className: "dst-intro" }, t("intro"))),
					error ? h("p", { className: "dst-error", role: "alert" }, error) : h("p", { className: "dst-hint" }, t("loading"))
				);
			}

			const helper = helperView(data, t);
			const settings = data.settings || {};
			const enabled = settings.enabled !== false;
			const override = settings.modelOverride || null;
			const defaultModel = data.defaultModel || null;
			const defaultKey = modelKey(override);
			const groups = Array.isArray(data.groups) ? data.groups : [];
			const defaultLabel = defaultModel ? `${defaultModel.provider} / ${defaultModel.model}` : "";
			const savedLine = saved ? h("span", { className: "dst-ok", role: "status" }, t("saved")) : null;

			const modelOptions = [h("option", { key: "__default__", value: "__default__" },
				t("followDefault") + " · " + (defaultModel ? t("defaultNow", { model: defaultLabel }) : t("noDefault"))
			)];
			for (const group of groups) {
				const options = (group.models || []).map((model) => h("option", {
					key: `${group.id}/${model.id}`,
					value: modelKey({ provider: group.id, model: model.id })
				}, model.name && model.name !== model.id ? `${model.name} (${model.id})` : model.id));
				modelOptions.push(h("optgroup", { key: group.id, label: group.name || group.id }, ...options));
			}
			if (override && !groups.some((group) => group.id === override.provider && (group.models || []).some((model) => model.id === override.model))) {
				modelOptions.push(h("option", { key: "unavailable", value: defaultKey }, `${override.provider} / ${override.model}`));
			}

			function onModelChange(event) {
				const value = event.target.value;
				if (value === "__default__") {
					update({ modelOverride: null });
					return;
				}
				try {
					const parsed = JSON.parse(value);
					if (Array.isArray(parsed) && parsed.length === 2) update({ modelOverride: { provider: parsed[0], model: parsed[1] } });
				} catch (err) {
					setError(t("saveFailed", { message: err.message || String(err) }));
				}
			}

			return h("section", { className: "dst-section" },
				h("div", { className: "dst-head" },
					h("h2", { className: "dst-title" }, t("title")),
					h("p", { className: "dst-intro" }, t("intro"))
				),
				error ? h("p", { className: "dst-error", role: "alert" }, error) : null,
				h("div", { className: "dst-card" },
					h("div", { className: "dst-row dst-rowTop" },
						h("div", { className: "dst-col" },
							h("span", { className: "dst-label" }, t("status")),
							h("div", { className: "dst-statusLine" },
								h("span", { className: `dst-dot ${helper.dot}`.trim(), "aria-hidden": "true" }),
								h("span", null, helper.text)
							),
							helper.error ? h("p", { className: "dst-error" }, helper.error) : null
						),
						h("button", { type: "button", className: "dst-btn", disabled: busy, onClick: load }, t("refresh"))
					)
				),
				h("div", { className: "dst-card" },
					h("div", { className: "dst-row dst-rowTop" },
						h("div", { className: "dst-col" },
							h("span", { className: "dst-label" }, t("enabled")),
							h("p", { className: "dst-hint" }, t("enabledHint"))
						),
						h("button", {
							type: "button",
							role: "switch",
							className: `dst-switch${enabled ? " dst-switchOn" : ""}`,
							"aria-checked": enabled ? "true" : "false",
							"aria-label": t("enabled"),
							disabled: busy,
							onClick: () => update({ enabled: !enabled })
						}, h("span", { className: "dst-switchTrack" }, h("span", { className: "dst-switchThumb" })))
					),
					h("div", { className: "dst-col" },
						h("div", { className: "dst-col" },
							h("label", { className: "dst-label", htmlFor: "dst-model-select" }, t("model")),
							h("p", { className: "dst-hint" }, t("modelHint"))
						),
						h("div", { className: "dst-modelRow" },
							h("select", {
								id: "dst-model-select",
								className: "dst-select",
								value: defaultKey,
								disabled: busy || groups.length === 0,
								onChange: onModelChange,
								"aria-label": t("model")
							}, ...modelOptions)
						)
					),
					savedLine
				),
				h("p", { className: "dst-note" }, t("scope", { max: String(settings.maxChars || 6000) })),
				h("p", { className: "dst-note" }, t("note"))
			);
		}

		async function apply(ctx) {
			const slots = ctx.get("slots");
			if (slots === undefined) return;
			ctx.effect(function installCss() {
				const style = document.createElement("style");
				style.setAttribute("data-plugin", PKG);
				style.textContent = CSS;
				document.head.appendChild(style);
				return function removeCss() { style.remove(); };
			});
			const locale = ctx.locale;
			if (locale && typeof locale.register === "function") {
				ctx.effect(() => locale.register(LOCALE_NS, { zh: ZH, en: EN }));
			}
			const bind = locale && typeof locale.bind === "function" ? locale.bind(LOCALE_NS) : (key) => key;
			const t = (key, vars) => {
				let value = bind(key);
				if (value === key) value = ZH[key] || key;
				if (vars) for (const [name, replacement] of Object.entries(vars)) value = value.replace(`{${name}}`, String(replacement));
				return value;
			};
			try {
				const disposeMount = await ctx.remote.$mount(REMOTE);
				ctx.effect(() => () => Promise.resolve().then(disposeMount).catch((err) => {
					console.error("[dsh-selection-translate] remote namespace unmount failed:", err);
				}));
			} catch (err) {
				console.error("[dsh-selection-translate] remote namespace mount failed:", err);
				return;
			}
			const remote = createRemote(ctx);
			ctx.effect(() => slots.inject("settings.section", () => slots.register(
				{ name: "settings.section", id: SECTION_ID, order: 45, label: () => t("nav") },
				(sectionProps) => h(SettingsSection, Object.assign({}, sectionProps, { remote, t }))
			)));
		}

		exports.apply = apply;
		exports.inject = ["slots", "remote", "locale"];
		return module.exports;
	}
});
