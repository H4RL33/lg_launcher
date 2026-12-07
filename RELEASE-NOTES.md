# Loosey Launcher v0.2.1-next.1

To receive this release, choose **Next preview** in **Settings → About → Version & Updates**.

## Added

- Set a compression memory budget in **Settings → Storage → Game archives**, or override it for a single archive in the Archive dialog.
- Move an existing archive from the new **Archived games** section in Storage. The launcher verifies the copy before changing its saved location.
- Create a folder from the toolbar in Files and in file and folder pickers.

## Changed

- Archive can compress multiple frames in parallel and reports progress as each frame is written. The launcher releases compression workers on cancellation and at gameplay checkpoints.
- The folder-watch indicator and review count appear at the bottom left. Operations shows work in progress and clears completed, failed, and canceled rows after six seconds.
- Operations and Notifications use smooth scrolling when motion is enabled.

## Fixed

- The Operations and Notifications fly-outs stay visible while sliding in and out.
- Tooltips size to fit their content. Collection cards in the Collections view keep their rectangular proportions as the window changes width.
