# XXLB (小小蓝白)

The character artwork and motions are from [MajdataPlay](https://github.com/TeamMajdata/MajdataPlay/tree/aa212d2101a8806d7d5ad30ecc9337cf1ed48c7a). Credits for the character, illustration and model remain with their respective creators.

The List companion uses the original Live2D `待机`, `触摸害羞k帧动画`, `鼓励k帧动画` and `哭哭k帧动画` motions. The offline exporter in `Tools/Companion/export_motion.py` evaluates the model at its authored 30 Hz, retaining vertex positions, layer opacity and the original draw order. MajMusic interpolates those samples at display time with a common camera and floor. The two eye meshes `ArtMesh26` and `ArtMesh27` also respond to the pointer. [List model and animation source](https://github.com/TeamMajdata/MajdataPlay/tree/aa212d2101a8806d7d5ad30ecc9337cf1ed48c7a/Assets/Models/xxlb)

The Game strip uses the original center, left and right perfect-hit sprites. `Tools/Companion/export_dance.py` aligns the standing sprite to the visible height, eye line and shoe position of the List poster, then registers every step at that scale. MajMusic follows the original four-strike cycle with a lighter, foot-anchored pulse. [Game sprite and animation source](https://github.com/TeamMajdata/MajdataPlay/tree/aa212d2101a8806d7d5ad30ecc9337cf1ed48c7a/Assets/Sprites/xxlb_dance)

The seven voice clips come from the List scene's `no_touch*.wav` recordings and are packaged as mono Ogg Vorbis. [Voice recordings](https://github.com/TeamMajdata/MajdataPlay/tree/aa212d2101a8806d7d5ad30ecc9337cf1ed48c7a/Assets/StreamingAssets/Voice)

The six written reactions come from the Chinese MajdataNet mascot dialogue. [MajdataNet dialogue source](https://github.com/TeamMajdata/MajdataNet/blob/e9db7b4b431954f2e9fefa7745d3650b93fc4671/src/locales/zh.json)
