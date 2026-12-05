# Loosey Launcher v0.2.0-next.3

This preview adds depth to interactive game artwork, remembers Social sign-ins, and makes the Home library smoother to scroll. To receive previews, choose **Next preview** in **Settings → About → Version & Updates**.

## Added

- Enable **Depth Parallax** in **Settings → Appearance → Motion** to give Game Details artwork a sense of depth as you move the pointer. The first opt-in downloads a 50 MB model. The launcher creates depth maps locally on your Windows GPU and caches them for later visits.
- Social now remembers your sign-in across launcher restarts and updates on the same Windows account and launcher profile. Sign in once after updating to activate it. Use **Sign out** or turn off **Enable Social** to clear the saved sign-in.

## Fixed

- Home prepares one extra row of portraits above and below the viewport. Artwork loading keeps the scroll height stable and the grid updates its visible rows only when scrolling crosses a row boundary.
