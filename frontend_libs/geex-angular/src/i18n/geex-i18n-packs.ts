const zhCN = {
  Geex: {
    editDraft: {
      saving: "正在保存, 请稍候.",
      currentPage: "当前页面",
      unsavedTitle: "{page}有尚未保存的更改",
      discardWarning: "放弃更改后, 已填写的内容将丢失.",
      keepEditing: "继续编辑",
      discardChanges: "放弃更改",
    },
  },
};

const enUS: typeof zhCN = {
  Geex: {
    editDraft: {
      saving: "Saving changes. Please wait.",
      currentPage: "This page",
      unsavedTitle: "{page} has unsaved changes",
      discardWarning: "Discarding these changes will erase your input.",
      keepEditing: "Keep editing",
      discardChanges: "Discard changes",
    },
  },
};

export const geexI18nPacks = { "zh-cn": zhCN, "en-us": enUS };
